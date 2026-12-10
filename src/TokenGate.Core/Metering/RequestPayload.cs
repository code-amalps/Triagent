namespace TokenGate.Core.Metering;

/// <summary>
/// A redacted prompt/response pair queued for background persistence. Payload writes are
/// telemetry: they must never block or fail the request path.
/// </summary>
public sealed class RequestPayloadRecord
{
    public string RequestId { get; set; } = string.Empty;

    public string TenantId { get; set; } = string.Empty;

    public string PromptRedacted { get; set; } = string.Empty;

    public string? ResponseRedacted { get; set; }

    public int RedactionCount { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Payload-writer counters exposed by the admin metering endpoint.</summary>
public sealed record PayloadWriterStats(long Enqueued, long Written, long Dropped, long Failed);

/// <summary>Queues redacted payloads for background persistence.</summary>
public interface IRequestPayloadWriter
{
    bool TryEnqueue(RequestPayloadRecord payload);

    PayloadWriterStats GetStats();
}
