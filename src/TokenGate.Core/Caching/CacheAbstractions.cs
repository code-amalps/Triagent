using TokenGate.Core.Models;

namespace TokenGate.Core.Caching;

/// <summary>
/// One cached chat completion. The entry carries the final assistant response plus the
/// savings that were realised when the entry was written, so a later hit can be metered
/// without calling a provider.
/// </summary>
public sealed class CacheEntry
{
    public string TenantId { get; set; } = string.Empty;

    /// <summary>Resolved deployment that produced the answer.</summary>
    public string Deployment { get; set; } = string.Empty;

    public ChatCompletionResponse Response { get; set; } = new();

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Tokens that would have been billed if the request had reached the provider.</summary>
    public int TokensSaved { get; set; }

    /// <summary>USD that would have been billed if the request had reached the provider.</summary>
    public decimal CostAvoidedUsd { get; set; }
}

/// <summary>Store-level statistics used by the admin cache endpoints.</summary>
public sealed record CacheStoreStats(long Entries, long ApproximateBytes);

/// <summary>
/// A tenant-scoped key/value store for exact cache entries. Implementations must be safe
/// for concurrent use; failures are handled by <see cref="IChatCache"/> so the request
/// path always fails open.
/// </summary>
public interface ICacheStore
{
    string Name { get; }

    Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken);

    Task<bool> SetAsync(string key, CacheEntry entry, TimeSpan timeToLive, CancellationToken cancellationToken);

    /// <summary>Removes every key with the supplied prefix. A null prefix removes everything.</summary>
    Task<long> PurgeAsync(string? keyPrefix, CancellationToken cancellationToken);

    Task<CacheStoreStats> GetStatsAsync(CancellationToken cancellationToken);
}

/// <summary>Process-wide cache counters plus the current store size.</summary>
public sealed record CacheStatsSnapshot(
    string Provider,
    bool Enabled,
    long Hits,
    long Misses,
    long Bypasses,
    long Stores,
    long Errors,
    long Entries,
    long ApproximateBytes,
    long TokensSaved,
    decimal CostAvoidedUsd)
{
    public double HitRatio => Hits + Misses == 0 ? 0d : (double)Hits / (Hits + Misses);
}

/// <summary>
/// Exact-cache facade used by the chat pipeline. It owns eligibility, key building,
/// timeouts, metrics and fail-open behaviour so callers never have to special-case a
/// broken cache backend.
/// </summary>
public interface IChatCache
{
    string ProviderName { get; }

    bool Enabled { get; }

    bool IsEligible(ChatRequest request, string? cacheDirective);

    bool IsStorable(string? finishReason);

    string BuildKey(string tenantId, string deployment, ChatRequest request);

    /// <summary>Returns an entry or null. Records a hit or miss internally.</summary>
    Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken);

    Task StoreAsync(string key, CacheEntry entry, CancellationToken cancellationToken);

    /// <summary>Records a request that was not eligible for caching.</summary>
    void RecordBypass();

    Task<CacheStatsSnapshot> GetStatsAsync(CancellationToken cancellationToken);

    /// <summary>Purges entries for one tenant, or all entries when tenantId is null.</summary>
    Task<long> PurgeAsync(string? tenantId, CancellationToken cancellationToken);
}
