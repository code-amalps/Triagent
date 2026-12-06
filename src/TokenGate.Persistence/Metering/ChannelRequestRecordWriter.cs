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
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
            db.Requests.AddRange(batch);
            await db.SaveChangesAsync(cancellationToken);
            Interlocked.Add(ref _written, batch.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Interlocked.Add(ref _failed, batch.Count);
            _logger.LogWarning(ex, "Dropped {Count} request records because the database write failed.", batch.Count);
        }
    }
}
