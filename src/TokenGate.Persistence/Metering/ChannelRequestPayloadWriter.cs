using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TokenGate.Core.Metering;
using TokenGate.Persistence.Entities;

namespace TokenGate.Persistence.Metering;

/// <summary>
/// Buffers redacted payloads in a bounded channel and persists them in batches. Payload
/// capture is best-effort: a full queue or a failing database drops rows rather than
/// slowing the request path.
/// </summary>
public sealed class ChannelRequestPayloadWriter : BackgroundService, IRequestPayloadWriter
{
    private readonly int _batchSize;
    private readonly Channel<RequestPayloadRecord> _channel;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ChannelRequestPayloadWriter> _logger;

    private long _enqueued;
    private long _written;
    private long _dropped;
    private long _failed;

    public ChannelRequestPayloadWriter(
        IServiceScopeFactory scopeFactory,
        ILogger<ChannelRequestPayloadWriter> logger,
        int queueCapacity = 5_000,
        int batchSize = 100)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _batchSize = Math.Max(1, batchSize);
        _channel = Channel.CreateBounded<RequestPayloadRecord>(
            new BoundedChannelOptions(Math.Max(1, queueCapacity))
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false
            });
    }

    public bool TryEnqueue(RequestPayloadRecord payload)
    {
        if (!_channel.Writer.TryWrite(payload))
        {
            Interlocked.Increment(ref _dropped);
            return false;
        }

        Interlocked.Increment(ref _enqueued);
        return true;
    }

    public PayloadWriterStats GetStats() => new(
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
                var batch = new List<RequestPayloadRecord>(_batchSize);
                while (batch.Count < _batchSize && _channel.Reader.TryRead(out var payload))
                {
                    batch.Add(payload);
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
        var batch = new List<RequestPayloadRecord>(_batchSize);
        while (_channel.Reader.TryRead(out var payload))
        {
            batch.Add(payload);
            if (batch.Count == _batchSize)
            {
                await PersistAsync(batch, CancellationToken.None);
                batch = new List<RequestPayloadRecord>(_batchSize);
            }
        }

        if (batch.Count > 0)
        {
            await PersistAsync(batch, CancellationToken.None);
        }
    }

    private async Task PersistAsync(List<RequestPayloadRecord> batch, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
            var entities = batch.Select(payload => new RequestPayloadEntity
            {
                RequestId = payload.RequestId,
                TenantId = payload.TenantId,
                PromptRedacted = payload.PromptRedacted,
                ResponseRedacted = payload.ResponseRedacted,
                RedactionCount = payload.RedactionCount,
                ExpiresAt = payload.ExpiresAt,
                CreatedAt = payload.CreatedAt
            }).ToList();

            db.RequestPayloads.AddRange(entities);
            await db.SaveChangesAsync(cancellationToken);
            Interlocked.Add(ref _written, entities.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Interlocked.Add(ref _failed, batch.Count);
            _logger.LogWarning(ex, "Dropped {Count} request payloads because the database write failed.", batch.Count);
        }
    }
}
