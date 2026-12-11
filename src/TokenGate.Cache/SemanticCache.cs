using Microsoft.Extensions.Logging;
using TokenGate.Core;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache;

/// <summary>
/// Semantic-cache facade used by the request pipeline. Every backend call is bounded by
/// <see cref="CacheOptions.SemanticTimeoutMs"/> and every failure is counted and treated as a
/// miss, so a broken embedder or vector store can never fail or delay a user request.
/// </summary>
public sealed class SemanticCache : ISemanticCache
{
    private readonly IEmbedder _embedder;
    private readonly ISemanticIndex _index;
    private readonly CacheOptions _options;
    private readonly SemanticMetrics _metrics;
    private readonly ILogger<SemanticCache> _logger;

    public SemanticCache(
        IEmbedder embedder,
        ISemanticIndex index,
        CacheOptions options,
        SemanticMetrics metrics,
        ILogger<SemanticCache> logger)
    {
        _embedder = embedder;
        _index = index;
        _options = options;
        _metrics = metrics;
        _logger = logger;
    }

    public string ProviderName => _index.Name;

    public string EmbedderName => _embedder.Name;

    public bool Enabled => _options.Enabled && _options.SemanticEnabled;

    public bool IsEligible(ChatRequest request, string? cacheDirective) =>
        SemanticEligibility.IsEligible(_options, request, cacheDirective);

    public double GetThreshold(string? deployment) => _options.GetSemanticThreshold(deployment);

    public string BuildScope(ChatRequest request, string? deployment = null) =>
        SemanticEligibility.BuildScope(request, deployment);

    public async Task<SemanticLookupResult?> LookupAsync(
        string tenantId,
        string deployment,
        ChatRequest request,
        CancellationToken cancellationToken)
    {
        if (!Enabled)
        {
            return null;
        }

        try
        {
            var text = request.GetLastUserText();
            var vector = await RunAsync(
                token => _embedder.EmbedAsync(text, token),
                "embedding",
                cancellationToken).ConfigureAwait(false);

            var scope = BuildScope(request, deployment);
            var match = await RunAsync(
                token => _index.SearchAsync(tenantId, scope, vector, token),
                "search",
                cancellationToken).ConfigureAwait(false);

            if (match is null)
            {
                _metrics.RecordMiss();
                return null;
            }

            if (!string.Equals(match.Entry.TenantId, tenantId, StringComparison.Ordinal) ||
                !string.Equals(match.Entry.ScopeHash, scope, StringComparison.Ordinal))
            {
                _metrics.RecordMiss();
                return null;
            }

            var threshold = GetThreshold(deployment);
            if (match.Similarity < threshold)
            {
                _metrics.RecordMiss();
                return null;
            }

            if (_options.SemanticNumericGuard &&
                SemanticGuard.Conflicts(
                    SemanticGuard.ExtractNumericSignature(text),
                    match.Entry.NumericSignature))
            {
                _metrics.RecordMiss();
                return null;
            }

            _metrics.RecordHit(match.Similarity);
            return new SemanticLookupResult(match.Entry.Cache, match.Similarity);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _metrics.RecordError();
            _logger.LogWarning(ex, "Semantic cache lookup failed; continuing without semantic reuse.");
            return null;
        }
    }

    public async Task StoreAsync(
        string tenantId,
        string deployment,
        ChatRequest request,
        CacheEntry entry,
        CancellationToken cancellationToken)
    {
        if (!Enabled)
        {
            return;
        }

        try
        {
            var text = request.GetLastUserText();
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            var vector = await RunAsync(
                token => _embedder.EmbedAsync(text, token),
                "embedding",
                cancellationToken).ConfigureAwait(false);

            if (entry.TenantId.Length == 0)
            {
                entry.TenantId = tenantId;
            }

            var indexEntry = new SemanticIndexEntry(
                Ulid.NewUlid(),
                tenantId,
                BuildScope(request, deployment),
                SemanticGuard.ExtractNumericSignature(text),
                vector,
                entry,
                DateTimeOffset.UtcNow);

            var ttl = TimeSpan.FromHours(Math.Max(1, _options.SemanticTtlHours));
            await RunAsync(
                async token =>
                {
                    await _index.AddAsync(indexEntry, ttl, token).ConfigureAwait(false);
                    return true;
                },
                "store",
                cancellationToken).ConfigureAwait(false);

            _metrics.RecordStore();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The response already completed; a cancelled store is harmless.
        }
        catch (Exception ex)
        {
            _metrics.RecordError();
            _logger.LogWarning(ex, "Semantic cache store failed; the response was served without semantic caching.");
        }
    }

    public void RecordBypass() => _metrics.RecordBypass();

    public async Task<SemanticCacheStats> GetStatsAsync(CancellationToken cancellationToken)
    {
        var indexStats = new SemanticIndexStats(ProviderName, 0, 0);
        try
        {
            indexStats = await RunAsync(
                token => _index.GetStatsAsync(token),
                "stats",
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _metrics.RecordError();
            _logger.LogWarning(ex, "Semantic cache stats failed; returning process counters only.");
        }

        var snapshot = _metrics.Snapshot();
        return new SemanticCacheStats(
            ProviderName,
            EmbedderName,
            Enabled,
            snapshot.Hits,
            snapshot.Misses,
            snapshot.Bypasses,
            snapshot.Stores,
            snapshot.Errors,
            snapshot.AverageSimilarity,
            indexStats.Entries,
            indexStats.ApproximateBytes);
    }

    public async Task<long> PurgeAsync(string? tenantId, CancellationToken cancellationToken)
    {
        try
        {
            return await RunAsync(
                token => _index.PurgeAsync(tenantId, token),
                "purge",
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _metrics.RecordError();
            _logger.LogWarning(ex, "Semantic cache purge failed.");
            return 0;
        }
    }

    private async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        string operationName,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(100, _options.SemanticTimeoutMs)));

        try
        {
            return await operation(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Semantic {operationName} timed out after {_options.SemanticTimeoutMs} ms.");
        }
    }
}
