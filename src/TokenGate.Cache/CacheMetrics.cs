using TokenGate.Core.Caching;

namespace TokenGate.Cache;

/// <summary>Lock-free counters for cache behaviour observed by this process.</summary>
public sealed class CacheMetrics
{
    private long _hits;
    private long _misses;
    private long _bypasses;
    private long _stores;
    private long _errors;
    private long _tokensSaved;
    private decimal _costAvoidedUsd;
    private readonly object _costGate = new();

    public void RecordHit(int tokensSaved, decimal costAvoidedUsd)
    {
        Interlocked.Increment(ref _hits);
        if (tokensSaved > 0)
        {
            Interlocked.Add(ref _tokensSaved, tokensSaved);
        }

        if (costAvoidedUsd > 0m)
        {
            lock (_costGate)
            {
                _costAvoidedUsd += costAvoidedUsd;
            }
        }
    }

    public void RecordMiss() => Interlocked.Increment(ref _misses);

    public void RecordBypass() => Interlocked.Increment(ref _bypasses);

    public void RecordStore() => Interlocked.Increment(ref _stores);

    public void RecordError() => Interlocked.Increment(ref _errors);

    public CacheMetricsSnapshot Snapshot()
    {
        decimal cost;
        lock (_costGate)
        {
            cost = _costAvoidedUsd;
        }

        return new CacheMetricsSnapshot(
            Interlocked.Read(ref _hits),
            Interlocked.Read(ref _misses),
            Interlocked.Read(ref _bypasses),
            Interlocked.Read(ref _stores),
            Interlocked.Read(ref _errors),
            Interlocked.Read(ref _tokensSaved),
            cost);
    }
}

/// <summary>Immutable view of the process cache counters.</summary>
public readonly record struct CacheMetricsSnapshot(
    long Hits,
    long Misses,
    long Bypasses,
    long Stores,
    long Errors,
    long TokensSaved,
    decimal CostAvoidedUsd);
