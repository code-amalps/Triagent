using TokenGate.Core.Caching;

namespace TokenGate.Cache;

/// <summary>Lock-free counters for semantic-cache behaviour observed by this process.</summary>
public sealed class SemanticMetrics
{
    private long _hits;
    private long _misses;
    private long _bypasses;
    private long _stores;
    private long _errors;
    private double _similarityTotal;
    private long _similarityCount;
    private readonly object _similarityGate = new();

    public void RecordHit(double similarity)
    {
        Interlocked.Increment(ref _hits);
        lock (_similarityGate)
        {
            _similarityTotal += Math.Clamp(similarity, 0d, 1d);
            _similarityCount++;
        }
    }

    public void RecordMiss() => Interlocked.Increment(ref _misses);

    public void RecordBypass() => Interlocked.Increment(ref _bypasses);

    public void RecordStore() => Interlocked.Increment(ref _stores);

    public void RecordError() => Interlocked.Increment(ref _errors);

    public SemanticMetricsSnapshot Snapshot()
    {
        lock (_similarityGate)
        {
            return new SemanticMetricsSnapshot(
                Interlocked.Read(ref _hits),
                Interlocked.Read(ref _misses),
                Interlocked.Read(ref _bypasses),
                Interlocked.Read(ref _stores),
                Interlocked.Read(ref _errors),
                _similarityCount == 0 ? null : _similarityTotal / _similarityCount);
        }
    }
}

/// <summary>Immutable view of the process semantic counters.</summary>
public readonly record struct SemanticMetricsSnapshot(
    long Hits,
    long Misses,
    long Bypasses,
    long Stores,
    long Errors,
    double? AverageSimilarity);
