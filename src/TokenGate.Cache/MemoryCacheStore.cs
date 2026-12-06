using System.Collections.Concurrent;
using System.Text.Json;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache;

/// <summary>
/// In-process exact cache. It stores entries in a concurrent dictionary with lazy expiry
/// so it can report entry counts and purge by tenant prefix without reflection.
/// </summary>
public sealed class MemoryCacheStore : ICacheStore
{
    private sealed record Item(CacheEntry Entry, DateTimeOffset ExpiresAt, long SizeBytes);

    private readonly ConcurrentDictionary<string, Item> _items = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _clock;
    private readonly int _maxEntries;

    public MemoryCacheStore(CacheOptions options)
        : this(options, static () => DateTimeOffset.UtcNow)
    {
    }

    public MemoryCacheStore(CacheOptions options, Func<DateTimeOffset> clock)
    {
        _clock = clock;
        _maxEntries = Math.Max(1, options.MemoryMaxEntries);
    }

    public string Name => "Memory";

    public Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken)
    {
        if (!_items.TryGetValue(key, out var item))
        {
            return Task.FromResult<CacheEntry?>(null);
        }

        if (item.ExpiresAt <= _clock())
        {
            _items.TryRemove(key, out _);
            return Task.FromResult<CacheEntry?>(null);
        }

        return Task.FromResult<CacheEntry?>(item.Entry);
    }

    public Task<bool> SetAsync(string key, CacheEntry entry, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        var size = key.Length + JsonSerializer.SerializeToUtf8Bytes(entry, JsonDefaults.Api).Length;
        _items[key] = new Item(entry, _clock() + timeToLive, size);
        Trim();
        return Task.FromResult(true);
    }

    public Task<long> PurgeAsync(string? keyPrefix, CancellationToken cancellationToken)
    {
        long removed = 0;
        if (string.IsNullOrEmpty(keyPrefix))
        {
            removed = _items.Count;
            _items.Clear();
            return Task.FromResult(removed);
        }

        foreach (var key in _items.Keys)
        {
            if (key.StartsWith(keyPrefix, StringComparison.Ordinal) && _items.TryRemove(key, out _))
            {
                removed++;
            }
        }

        return Task.FromResult(removed);
    }

    public Task<CacheStoreStats> GetStatsAsync(CancellationToken cancellationToken)
    {
        PruneExpired();
        return Task.FromResult(new CacheStoreStats(_items.Count, _items.Values.Sum(x => x.SizeBytes)));
    }

    private void Trim()
    {
        if (_items.Count <= _maxEntries)
        {
            return;
        }

        PruneExpired();
        if (_items.Count <= _maxEntries)
        {
            return;
        }

        var overflow = _items.Count - _maxEntries;
        foreach (var key in _items
                     .OrderBy(x => x.Value.ExpiresAt)
                     .ThenBy(x => x.Key, StringComparer.Ordinal)
                     .Take(overflow)
                     .Select(x => x.Key))
        {
            _items.TryRemove(key, out _);
        }
    }

    private void PruneExpired()
    {
        var now = _clock();
        foreach (var pair in _items)
        {
            if (pair.Value.ExpiresAt <= now)
            {
                _items.TryRemove(pair.Key, out _);
            }
        }
    }
}
