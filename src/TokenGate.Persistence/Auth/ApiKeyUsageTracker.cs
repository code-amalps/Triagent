using System.Collections.Concurrent;

namespace TokenGate.Persistence.Auth;

/// <summary>
/// Collects the last time each database-backed key was seen. Authentication never waits for a
/// write; a background flusher persists the timestamps in batches.
/// </summary>
public sealed class ApiKeyUsageTracker
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _pending = new(StringComparer.Ordinal);

    public void MarkUsed(string keyId)
    {
        // Configured bootstrap keys use non-ULID ids such as "dev-admin" and have no row.
        if (keyId.Length != 26)
        {
            return;
        }

        _pending.TryAdd(keyId, DateTimeOffset.UtcNow);
    }

    public IReadOnlyDictionary<string, DateTimeOffset> Drain()
    {
        if (_pending.IsEmpty)
        {
            return new Dictionary<string, DateTimeOffset>();
        }

        var drained = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        foreach (var pair in _pending)
        {
            if (_pending.TryRemove(pair.Key, out var timestamp))
            {
                drained[pair.Key] = timestamp;
            }
        }

        return drained;
    }
}
