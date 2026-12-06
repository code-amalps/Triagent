using Microsoft.Extensions.Logging;
using TokenGate.Core;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache;

/// <summary>
/// Cache facade used by the request pipeline. Every store call is bounded by
/// <see cref="CacheOptions.OperationTimeoutMs"/> and every failure is counted and treated
/// as a miss, so a broken Redis instance can never fail a user request.
/// </summary>
public sealed class ChatCache : IChatCache
{
    private readonly ICacheStore _store;
    private readonly CacheOptions _options;
    private readonly CacheMetrics _metrics;
    private readonly ILogger<ChatCache> _logger;

    public ChatCache(
        ICacheStore store,
        CacheOptions options,
        CacheMetrics metrics,
        ILogger<ChatCache> logger)
    {
        _store = store;
        _options = options;
        _metrics = metrics;
        _logger = logger;
    }

    public string ProviderName => _store.Name;

    public bool Enabled => _options.Enabled;

    public bool IsEligible(ChatRequest request, string? cacheDirective) =>
        CacheEligibility.IsEligible(_options, request, cacheDirective);

    public bool IsStorable(string? finishReason) =>
        CacheEligibility.IsStorable(_options, finishReason);

    public string BuildKey(string tenantId, string deployment, ChatRequest request) =>
        CacheKeyBuilder.Build(tenantId, deployment, request);

    public async Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var entry = await RunAsync(
                () => _store.GetAsync(key, cancellationToken),
                "lookup",
                cancellationToken).ConfigureAwait(false);

            if (entry is null)
            {
                _metrics.RecordMiss();
                return null;
            }

            _metrics.RecordHit(entry.TokensSaved, entry.CostAvoidedUsd);
            return entry;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _metrics.RecordError();
            _logger.LogWarning(ex, "Cache lookup failed; continuing without cache.");
            return null;
        }
    }

    public async Task StoreAsync(string key, CacheEntry entry, CancellationToken cancellationToken)
    {
        var ttl = TimeSpan.FromHours(Math.Max(1, _options.TtlHours));
        try
        {
            var stored = await RunAsync(
                () => _store.SetAsync(key, entry, ttl, cancellationToken),
                "store",
                cancellationToken).ConfigureAwait(false);

            if (stored)
            {
                _metrics.RecordStore();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The response already completed; a cancelled store is harmless.
        }
        catch (Exception ex)
        {
            _metrics.RecordError();
            _logger.LogWarning(ex, "Cache store failed; the response was served without caching.");
        }
    }

    public void RecordBypass() => _metrics.RecordBypass();

    public async Task<CacheStatsSnapshot> GetStatsAsync(CancellationToken cancellationToken)
    {
        var storeStats = new CacheStoreStats(0, 0);
        try
        {
            storeStats = await RunAsync(
                () => _store.GetStatsAsync(cancellationToken),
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
            _logger.LogWarning(ex, "Cache stats failed; returning process counters only.");
        }

        var snapshot = _metrics.Snapshot();
        return new CacheStatsSnapshot(
            ProviderName,
            Enabled,
            snapshot.Hits,
            snapshot.Misses,
            snapshot.Bypasses,
            snapshot.Stores,
            snapshot.Errors,
            storeStats.Entries,
            storeStats.ApproximateBytes,
            snapshot.TokensSaved,
            snapshot.CostAvoidedUsd);
    }

    public async Task<long> PurgeAsync(string? tenantId, CancellationToken cancellationToken)
    {
        var prefix = string.IsNullOrWhiteSpace(tenantId)
            ? ProductInfo.CacheKeyPrefix
            : $"{ProductInfo.CacheKeyPrefix}{tenantId}:";

        try
        {
            return await RunAsync(
                () => _store.PurgeAsync(prefix, cancellationToken),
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
            _logger.LogWarning(ex, "Cache purge failed.");
            return 0;
        }
    }

    private async Task<T> RunAsync<T>(
        Func<Task<T>> operation,
        string operationName,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(50, _options.OperationTimeoutMs)));

        var task = operation();
        var delay = Task.Delay(Timeout.InfiniteTimeSpan, timeout.Token);
        var completed = await Task.WhenAny(task, delay).ConfigureAwait(false);

        if (completed != task)
        {
            Observe(task);
            throw new TimeoutException(
                $"Cache {operationName} timed out after {_options.OperationTimeoutMs} ms.");
        }

        return await task.ConfigureAwait(false);
    }

    private static void Observe(Task task)
    {
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
