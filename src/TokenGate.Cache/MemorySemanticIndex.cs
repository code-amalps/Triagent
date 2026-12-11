using System.Collections.Concurrent;
using System.Text.Json;
using TokenGate.Core;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache;

/// <summary>
/// In-process semantic index using brute-force cosine search. It is the default development
/// backend and is bounded by <see cref="CacheOptions.SemanticMaxEntries"/>.
/// </summary>
public sealed class MemorySemanticIndex : ISemanticIndex
{
    private sealed record Item(SemanticIndexEntry Entry, DateTimeOffset ExpiresAt, long SizeBytes);

    private readonly ConcurrentDictionary<string, Item> _items = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _clock;
    private readonly int _maxEntries;

    public MemorySemanticIndex(CacheOptions options)
        : this(options, static () => DateTimeOffset.UtcNow)
    {
    }

    public MemorySemanticIndex(CacheOptions options, Func<DateTimeOffset> clock)
    {
        _clock = clock;
        _maxEntries = Math.Max(1, options.SemanticMaxEntries);
    }

    public string Name => "Memory";

    public Task AddAsync(SemanticIndexEntry entry, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();

        var key = BuildKey(entry.TenantId, entry.Id);
        var expiresAt = _clock() + (timeToLive <= TimeSpan.Zero ? TimeSpan.FromHours(1) : timeToLive);
        var size = 128L + (entry.Vector.Length * sizeof(float)) +
                   JsonSerializer.SerializeToUtf8Bytes(entry.Cache, JsonDefaults.Api).Length;

        _items[key] = new Item(entry, expiresAt, size);
        Trim();
        return Task.CompletedTask;
    }

    public Task<SemanticMatch?> SearchAsync(
        string tenantId,
        string scopeHash,
        float[] vector,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentNullException.ThrowIfNull(vector);
        cancellationToken.ThrowIfCancellationRequested();

        PruneExpired();
        SemanticMatch? best = null;
        foreach (var item in _items.Values)
        {
            if (!string.Equals(item.Entry.TenantId, tenantId, StringComparison.Ordinal) ||
                !string.Equals(item.Entry.ScopeHash, scopeHash, StringComparison.Ordinal))
            {
                continue;
            }

            var similarity = DeterministicEmbedder.Similarity(vector, item.Entry.Vector);
            if (best is null || similarity > best.Similarity)
            {
                best = new SemanticMatch(item.Entry, similarity);
            }
        }

        return Task.FromResult(best);
    }

    public Task<long> PurgeAsync(string? tenantId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long removed = 0;
        foreach (var pair in _items)
        {
            if (!string.IsNullOrWhiteSpace(tenantId) &&
                !string.Equals(pair.Value.Entry.TenantId, tenantId, StringComparison.Ordinal))
            {
                continue;
            }

            if (_items.TryRemove(pair.Key, out _))
            {
                removed++;
            }
        }

        return Task.FromResult(removed);
    }

    public Task<SemanticIndexStats> GetStatsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PruneExpired();
        return Task.FromResult(new SemanticIndexStats(
            Name,
            _items.Count,
            _items.Values.Sum(item => item.SizeBytes)));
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
                     .OrderBy(pair => pair.Value.ExpiresAt)
                     .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                     .Take(overflow)
                     .Select(pair => pair.Key))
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

    private static string BuildKey(string tenantId, string id) => $"{tenantId}:{id}";
}
