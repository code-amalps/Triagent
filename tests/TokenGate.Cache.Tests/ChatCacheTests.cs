using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using TokenGate.Cache;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache.Tests;

public sealed class ChatCacheTests
{
    [Fact]
    public async Task Hit_and_miss_counters_and_savings_are_recorded()
    {
        var metrics = new CacheMetrics();
        var cache = CreateCache(new MemoryCacheStore(new CacheOptions()), metrics);

        (await cache.GetAsync("missing", CancellationToken.None)).Should().BeNull();

        var entry = Entry();
        await cache.StoreAsync("tg:cache:tenant-a:1", entry, CancellationToken.None);

        (await cache.GetAsync("tg:cache:tenant-a:1", CancellationToken.None)).Should().NotBeNull();

        var stats = await cache.GetStatsAsync(CancellationToken.None);
        stats.Hits.Should().Be(1);
        stats.Misses.Should().Be(1);
        stats.Stores.Should().Be(1);
        stats.Entries.Should().Be(1);
        stats.TokensSaved.Should().Be(12);
        stats.CostAvoidedUsd.Should().Be(0.00042m);
        stats.HitRatio.Should().Be(0.5d);
    }

    [Fact]
    public async Task Store_failure_fails_open_and_is_counted()
    {
        var metrics = new CacheMetrics();
        var cache = CreateCache(new ThrowingStore(), metrics);

        (await cache.GetAsync("key", CancellationToken.None)).Should().BeNull();

        var stats = await cache.GetStatsAsync(CancellationToken.None);
        stats.Provider.Should().Be("Throwing");
        stats.Errors.Should().BeGreaterThan(0);
        stats.Hits.Should().Be(0);
        stats.Misses.Should().Be(0);
    }

    [Fact]
    public async Task Slow_store_times_out_instead_of_blocking_the_request()
    {
        var metrics = new CacheMetrics();
        // A hung store well beyond the 10 s bound; the bound tolerates CI scheduling stalls
        // while still failing if the request waits for the store instead of timing out.
        var cache = CreateCache(new SlowStore(TimeSpan.FromSeconds(30)), metrics);
        var stopwatch = Stopwatch.StartNew();

        var entry = await cache.GetAsync("key", CancellationToken.None);

        entry.Should().BeNull();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        (await cache.GetStatsAsync(CancellationToken.None)).Errors.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Purge_targets_one_tenant_prefix()
    {
        var cache = CreateCache(new MemoryCacheStore(new CacheOptions()), new CacheMetrics());
        await cache.StoreAsync("tg:cache:tenant-a:1", Entry("tenant-a"), CancellationToken.None);
        await cache.StoreAsync("tg:cache:tenant-b:1", Entry("tenant-b"), CancellationToken.None);

        var removed = await cache.PurgeAsync("tenant-a", CancellationToken.None);

        removed.Should().Be(1);
        (await cache.GetAsync("tg:cache:tenant-a:1", CancellationToken.None)).Should().BeNull();
        (await cache.GetAsync("tg:cache:tenant-b:1", CancellationToken.None)).Should().NotBeNull();
    }

    [Fact]
    public async Task Failure_after_a_successful_hit_fails_open()
    {
        var store = new ToggleStore();
        var metrics = new CacheMetrics();
        var cache = CreateCache(store, metrics);

        await cache.StoreAsync("key", Entry(), CancellationToken.None);
        (await cache.GetAsync("key", CancellationToken.None)).Should().NotBeNull();

        store.Fail = true;

        (await cache.GetAsync("key", CancellationToken.None)).Should().BeNull();
        (await cache.GetStatsAsync(CancellationToken.None)).Errors.Should().BeGreaterThan(0);
    }

    private static ChatCache CreateCache(ICacheStore store, CacheMetrics metrics) =>
        new(
            store,
            new CacheOptions { OperationTimeoutMs = 100 },
            metrics,
            NullLogger<ChatCache>.Instance);

    private static CacheEntry Entry(string tenantId = "tenant-a") => new()
    {
        TenantId = tenantId,
        Deployment = "mock-small",
        TokensSaved = 12,
        CostAvoidedUsd = 0.00042m,
        Response = new ChatCompletionResponse
        {
            Id = "chatcmpl-test",
            Created = 1,
            Model = "mock-small",
            Choices = [new ChatChoice { Index = 0, Message = ChatMessage.Text("assistant", "Hello") }],
            Usage = new Usage { PromptTokens = 4, CompletionTokens = 8, TotalTokens = 12 }
        }
    };

    private sealed class ToggleStore : ICacheStore
    {
        private readonly MemoryCacheStore _inner = new(new CacheOptions());

        public bool Fail { get; set; }

        public string Name => "Toggle";

        public Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken) =>
            Fail
                ? throw new InvalidOperationException("cache down")
                : _inner.GetAsync(key, cancellationToken);

        public Task<bool> SetAsync(string key, CacheEntry entry, TimeSpan timeToLive, CancellationToken cancellationToken) =>
            Fail
                ? throw new InvalidOperationException("cache down")
                : _inner.SetAsync(key, entry, timeToLive, cancellationToken);

        public Task<long> PurgeAsync(string? keyPrefix, CancellationToken cancellationToken) =>
            Fail
                ? throw new InvalidOperationException("cache down")
                : _inner.PurgeAsync(keyPrefix, cancellationToken);

        public Task<CacheStoreStats> GetStatsAsync(CancellationToken cancellationToken) =>
            Fail
                ? throw new InvalidOperationException("cache down")
                : _inner.GetStatsAsync(cancellationToken);
    }

    private sealed class ThrowingStore : ICacheStore
    {
        public string Name => "Throwing";

        public Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("cache down");

        public Task<bool> SetAsync(string key, CacheEntry entry, TimeSpan timeToLive, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("cache down");

        public Task<long> PurgeAsync(string? keyPrefix, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("cache down");

        public Task<CacheStoreStats> GetStatsAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("cache down");
    }

    private sealed class SlowStore : ICacheStore
    {
        private readonly TimeSpan _delay;

        public SlowStore(TimeSpan delay) => _delay = delay;

        public string Name => "Slow";

        public async Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken)
        {
            await Task.Delay(_delay, cancellationToken);
            return null;
        }

        public Task<bool> SetAsync(string key, CacheEntry entry, TimeSpan timeToLive, CancellationToken cancellationToken) =>
            Task.FromResult(true);

        public Task<long> PurgeAsync(string? keyPrefix, CancellationToken cancellationToken) =>
            Task.FromResult(0L);

        public Task<CacheStoreStats> GetStatsAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new CacheStoreStats(0, 0));
    }
}
