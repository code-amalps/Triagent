namespace TokenGate.Core.Metering;

/// <summary>Cache status values recorded for a request.</summary>
public static class CacheStatuses
{
    public const string Miss = "MISS";
    public const string HitExact = "HIT-EXACT";
    public const string HitSemantic = "HIT-SEMANTIC";
    public const string Bypass = "BYPASS";
}

/// <summary>
/// One metered gateway request. This type is persistence-agnostic so the API can enqueue
/// records without taking a dependency on EF Core.
/// </summary>
public sealed class RequestRecord
{
    public string Id { get; set; } = string.Empty;

    public string TenantId { get; set; } = string.Empty;

    public string? TeamId { get; set; }

    public string KeyId { get; set; } = string.Empty;

    public string? App { get; set; }

    public string? Feature { get; set; }

    public string? UserHash { get; set; }

    public string? Tags { get; set; }

    public string? ExperimentId { get; set; }

    public string? Variant { get; set; }

    public string RequestedModel { get; set; } = string.Empty;

    public string? ServedDeployment { get; set; }

    public string? RouteReason { get; set; }

    public string? FallbackFrom { get; set; }

    public string CacheStatus { get; set; } = CacheStatuses.Miss;

    public double? Similarity { get; set; }

    public bool Streamed { get; set; }

    public bool Internal { get; set; }

    public int PromptTokens { get; set; }

    public int CompletionTokens { get; set; }

    public int CachedPromptTokens { get; set; }

    public bool TokensEstimated { get; set; }

    public int TokensSaved { get; set; }

    public decimal CostUsd { get; set; }

    public decimal CostAvoidedUsd { get; set; }

    public int LatencyMs { get; set; }

    public int? TtfbMs { get; set; }

    public int StatusCode { get; set; }

    public string? ErrorCode { get; set; }

    public string? FinishReason { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Non-blocking request-record writer statistics.</summary>
public sealed record MeteringStats(long Enqueued, long Written, long Dropped, long Failed);

/// <summary>
/// Queues request records for background persistence. Implementations must never block
/// the request path; when the queue or database is unavailable records are dropped and
/// counted.
/// </summary>
public interface IRequestRecordWriter
{
    bool TryEnqueue(RequestRecord record);

    MeteringStats GetStats();
}
