using System.Collections.Concurrent;
using TokenGate.Core.Configuration;

namespace TokenGate.Api.RateLimiting;

/// <summary>The outcome of one rate-limit decision.</summary>
public sealed record RateLimitDecision(bool Allowed, int Limit, int Remaining, int RetryAfterSeconds);

/// <summary>
/// Process-local token bucket per gateway key. The steady rate is
/// <see cref="RateLimitOptions.RequestsPerMinute"/> per minute and the bucket capacity is
/// <see cref="RateLimitOptions.Burst"/>. Buckets are pruned after a period of inactivity so a
/// long-running instance cannot accumulate unbounded key state.
/// </summary>
public sealed class KeyRateLimiter
{
    private sealed class Bucket
    {
        public double Tokens;
        public DateTimeOffset LastRefill;
        public DateTimeOffset LastSeen;
    }

    private static readonly TimeSpan IdleEviction = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _clock;
    private long _attempts;

    public KeyRateLimiter()
        : this(static () => DateTimeOffset.UtcNow)
    {
    }

    public KeyRateLimiter(Func<DateTimeOffset> clock)
    {
        _clock = clock;
    }

    public RateLimitDecision Acquire(string key, RateLimitOptions options)
    {
        var perMinute = Math.Max(1, options.RequestsPerMinute);
        var capacity = Math.Max(1, options.Burst <= 0 ? perMinute : options.Burst);
        var refillPerSecond = perMinute / 60d;
        var now = _clock();

        if (Interlocked.Increment(ref _attempts) % 256 == 0)
        {
            Prune(now);
        }

        var bucket = _buckets.GetOrAdd(key, _ => new Bucket
        {
            Tokens = capacity,
            LastRefill = now,
            LastSeen = now
        });

        lock (bucket)
        {
            var elapsed = Math.Max(0d, (now - bucket.LastRefill).TotalSeconds);
            bucket.Tokens = Math.Min(capacity, bucket.Tokens + (elapsed * refillPerSecond));
            bucket.LastRefill = now;
            bucket.LastSeen = now;

            if (bucket.Tokens >= 1d)
            {
                bucket.Tokens -= 1d;
                return new RateLimitDecision(
                    true,
                    capacity,
                    (int)Math.Floor(bucket.Tokens),
                    0);
            }

            var seconds = refillPerSecond <= 0d ? 60 : (int)Math.Ceiling((1d - bucket.Tokens) / refillPerSecond);
            return new RateLimitDecision(false, capacity, 0, Math.Max(1, seconds));
        }
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var pair in _buckets)
        {
            if (now - pair.Value.LastSeen > IdleEviction)
            {
                _buckets.TryRemove(pair.Key, out _);
            }
        }
    }
}
