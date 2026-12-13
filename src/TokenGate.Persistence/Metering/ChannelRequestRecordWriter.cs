using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TokenGate.Core.Metering;

namespace TokenGate.Persistence.Metering;

/// <summary>
/// Buffers request records in a bounded channel and persists them in batches. The request
/// path only ever calls <see cref="TryEnqueue"/>; a full queue or a failing database drops
/// records instead of slowing requests down.
/// </summary>
public sealed class ChannelRequestRecordWriter : BackgroundService, IRequestRecordWriter
{
    private readonly int _batchSize;
    private readonly Channel<RequestRecord> _channel;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ChannelRequestRecordWriter> _logger;

    private long _enqueued;
    private long _written;
    private long _dropped;
    private long _failed;

    public ChannelRequestRecordWriter(
        IServiceScopeFactory scopeFactory,
        ILogger<ChannelRequestRecordWriter> logger,
        int queueCapacity = 10_000,
        int batchSize = 200)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _batchSize = Math.Max(1, batchSize);
        _channel = Channel.CreateBounded<RequestRecord>(new BoundedChannelOptions(Math.Max(1, queueCapacity))
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
    }

    public bool TryEnqueue(RequestRecord record)
    {
        Interlocked.Increment(ref _enqueued);
        if (_channel.Writer.TryWrite(record))
        {
            return true;
        }

        Interlocked.Increment(ref _dropped);
        return false;
    }

    public MeteringStats GetStats() => new(
        Interlocked.Read(ref _enqueued),
        Interlocked.Read(ref _written),
        Interlocked.Read(ref _dropped),
        Interlocked.Read(ref _failed));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await _channel.Reader.WaitToReadAsync(stoppingToken))
            {
                var batch = new List<RequestRecord>(_batchSize);
                while (batch.Count < _batchSize && _channel.Reader.TryRead(out var record))
                {
                    batch.Add(record);
                }

                if (batch.Count > 0)
                {
                    await PersistAsync(batch, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            await DrainAsync();
        }
    }

    private async Task DrainAsync()
    {
        var batch = new List<RequestRecord>(_batchSize);
        while (_channel.Reader.TryRead(out var record))
        {
            batch.Add(record);
            if (batch.Count == _batchSize)
            {
                await PersistAsync(batch, CancellationToken.None);
                batch = new List<RequestRecord>(_batchSize);
            }
        }

        if (batch.Count > 0)
        {
            await PersistAsync(batch, CancellationToken.None);
        }
    }

    private async Task PersistAsync(List<RequestRecord> batch, CancellationToken cancellationToken)
    {
        var (unique, duplicates) = Deduplicate(batch);
        var failure = await TryWriteAsync(unique, cancellationToken);
        if (failure is null)
        {
            // The same record enqueued twice is the same row; count both as accepted.
            Interlocked.Add(ref _written, batch.Count);
            return;
        }

        if (!IsDuplicateKey(failure))
        {
            // A real outage should not turn into one connection attempt per row. Drop the
            // batch exactly as before; the queue and drop counters absorb the loss.
            Interlocked.Add(ref _failed, batch.Count);
            _logger.LogWarning(failure, "Dropped {Count} request records because the database write failed.", batch.Count);
            return;
        }

        // Another replica (or a retry) already wrote one of the request ULIDs. Retry row by
        // row so a single duplicate does not discard the rest of the batch; the primary key
        // makes the insert idempotent.
        var written = 0;
        foreach (var record in unique)
        {
            if (await TryWriteAsync([record], cancellationToken) is null)
            {
                written += 1 + duplicates.GetValueOrDefault(record.Id);
            }
        }

        var failed = batch.Count - written;
        if (written > 0)
        {
            Interlocked.Add(ref _written, written);
            _logger.LogDebug(
                "Persisted {Written} request records individually after duplicate keys in a batch of {Count}.",
                written,
                batch.Count);
        }

        if (failed > 0)
        {
            Interlocked.Add(ref _failed, failed);
            _logger.LogWarning(
                "Dropped {Count} duplicate or failing request records from a batch of {Count}.",
                failed,
                batch.Count);
        }
    }

    /// <summary>Splits a batch into unique request ULIDs and the repeat counts per ULID.</summary>
    private static (List<RequestRecord> Unique, Dictionary<string, int> Duplicates) Deduplicate(
        List<RequestRecord> batch)
    {
        var unique = new List<RequestRecord>(batch.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var record in batch)
        {
            if (seen.Add(record.Id))
            {
                unique.Add(record);
            }
            else
            {
                duplicates[record.Id] = duplicates.GetValueOrDefault(record.Id) + 1;
            }
        }

        return (unique, duplicates);
    }

    /// <summary>Attempts one insert. Returns null on success or the exception on failure.</summary>
    private async Task<Exception?> TryWriteAsync(
        IReadOnlyList<RequestRecord> batch,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
            db.Requests.AddRange(batch);
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ex;
        }
    }

    /// <summary>
    /// Detects the duplicate-key shapes produced by SQLite, SQL Server and EF's own change
    /// tracker. Only these trigger the row-by-row retry used for idempotent writes.
    /// </summary>
    private static bool IsDuplicateKey(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is Microsoft.Data.Sqlite.SqliteException sqlite &&
                (sqlite.SqliteErrorCode == 19 || sqlite.SqliteExtendedErrorCode is 1555 or 2067))
            {
                return true;
            }

            if (current.Message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("PRIMARY KEY constraint", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("Cannot insert duplicate key", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("duplicate key row", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("already being tracked", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
