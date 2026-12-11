using TokenGate.Core.Models;

namespace TokenGate.Core.Caching;

/// <summary>
/// Produces a fixed-size embedding for a text. Implementations must be deterministic for the
/// same input and must fail fast rather than block the request path indefinitely.
/// </summary>
public interface IEmbedder
{
    /// <summary>Human-readable provider name used by diagnostics.</summary>
    string Name { get; }

    /// <summary>Size of every vector returned by this embedder.</summary>
    int Dimensions { get; }

    Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken);
}

/// <summary>One entry in the semantic vector index.</summary>
public sealed record SemanticIndexEntry(
    string Id,
    string TenantId,
    string ScopeHash,
    string NumericSignature,
    float[] Vector,
    CacheEntry Cache,
    DateTimeOffset CreatedAt);

/// <summary>A nearest-neighbour result with its cosine similarity in the range [-1, 1].</summary>
public sealed record SemanticMatch(SemanticIndexEntry Entry, double Similarity);

/// <summary>Store-level counters for the semantic vector index.</summary>
public sealed record SemanticIndexStats(string Provider, long Entries, long ApproximateBytes);

/// <summary>
/// A tenant-scoped vector store. Implementations must never return an entry from another
/// tenant or scope; the facade still re-checks both as defence in depth.
/// </summary>
public interface ISemanticIndex
{
    string Name { get; }

    Task AddAsync(SemanticIndexEntry entry, TimeSpan timeToLive, CancellationToken cancellationToken);

    Task<SemanticMatch?> SearchAsync(
        string tenantId,
        string scopeHash,
        float[] vector,
        CancellationToken cancellationToken);

    Task<long> PurgeAsync(string? tenantId, CancellationToken cancellationToken);

    Task<SemanticIndexStats> GetStatsAsync(CancellationToken cancellationToken);
}

/// <summary>A cache entry recovered from the semantic index plus the similarity that matched it.</summary>
public sealed record SemanticLookupResult(CacheEntry Entry, double Similarity);

/// <summary>Process-lifetime semantic cache counters plus current index size.</summary>
public sealed record SemanticCacheStats(
    string Provider,
    string Embedder,
    bool Enabled,
    long Hits,
    long Misses,
    long Bypasses,
    long Stores,
    long Errors,
    double? AverageSimilarity,
    long Entries,
    long ApproximateBytes)
{
    public double HitRatio => Hits + Misses == 0 ? 0d : (double)Hits / (Hits + Misses);
}

/// <summary>
/// Semantic-cache facade used by the request pipeline. It owns eligibility, embedding,
/// thresholds, timeouts, metrics and fail-open behaviour.
/// </summary>
public interface ISemanticCache
{
    string ProviderName { get; }

    string EmbedderName { get; }

    bool Enabled { get; }

    bool IsEligible(ChatRequest request, string? cacheDirective);

    double GetThreshold(string? deployment);

    string BuildScope(ChatRequest request, string? deployment = null);

    Task<SemanticLookupResult?> LookupAsync(
        string tenantId,
        string deployment,
        ChatRequest request,
        CancellationToken cancellationToken);

    Task StoreAsync(
        string tenantId,
        string deployment,
        ChatRequest request,
        CacheEntry entry,
        CancellationToken cancellationToken);

    void RecordBypass();

    Task<SemanticCacheStats> GetStatsAsync(CancellationToken cancellationToken);

    Task<long> PurgeAsync(string? tenantId, CancellationToken cancellationToken);
}
