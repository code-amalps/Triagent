using FluentAssertions;
using TokenGate.Cache;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache.Tests;

public sealed class MemoryCacheStoreTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    [Fact]
    public async Task Set_and_get_round_trip()
    {
        var store = CreateStore(out _);
        var entry = Entry("tenant-a");

        (await store.SetAsync("tg:cache:tenant-a:1", entry, TimeSpan.FromHours(1), CancellationToken.None))
            .Should().BeTrue();

        var loaded = await store.GetAsync("tg:cache:tenant-a:1", CancellationToken.None);
        loaded.Should().NotBeNull();
        loaded!.TenantId.Should().Be("tenant-a");
        loaded.TokensSaved.Should().Be(12);
        loaded.CostAvoidedUsd.Should().Be(0.00042m);
    }

    [Fact]
    public async Task Entries_expire_after_the_configured_ttl()
    {
        var store = CreateStore(out var clock);
        await store.SetAsync("key", Entry("tenant-a"), TimeSpan.FromMinutes(5), CancellationToken.None);

        clock.Advance(TimeSpan.FromMinutes(4));
        (await store.GetAsync("key", CancellationToken.None)).Should().NotBeNull();

        clock.Advance(TimeSpan.FromMinutes(2));
        (await store.GetAsync("key", CancellationToken.None)).Should().BeNull();

        var stats = await store.GetStatsAsync(CancellationToken.None);
        stats.Entries.Should().Be(0);
    }

    [Fact]
    public async Task Purge_only_removes_the_requested_tenant_prefix()
    {
        var store = CreateStore(out _);
        await store.SetAsync("tg:cache:tenant-a:1", Entry("tenant-a"), TimeSpan.FromHours(1), CancellationToken.None);
        await store.SetAsync("tg:cache:tenant-a:2", Entry("tenant-a"), TimeSpan.FromHours(1), CancellationToken.None);
        await store.SetAsync("tg:cache:tenant-b:1", Entry("tenant-b"), TimeSpan.FromHours(1), CancellationToken.None);

        var removed = await store.PurgeAsync("tg:cache:tenant-a:", CancellationToken.None);

        removed.Should().Be(2);
        (await store.GetAsync("tg:cache:tenant-a:1", CancellationToken.None)).Should().BeNull();
        (await store.GetAsync("tg:cache:tenant-b:1", CancellationToken.None)).Should().NotBeNull();
    }

    [Fact]
    public async Task Purge_without_prefix_removes_everything()
    {
        var store = CreateStore(out _);
        await store.SetAsync("tg:cache:tenant-a:1", Entry("tenant-a"), TimeSpan.FromHours(1), CancellationToken.None);
        await store.SetAsync("tg:cache:tenant-b:1", Entry("tenant-b"), TimeSpan.FromHours(1), CancellationToken.None);

        (await store.PurgeAsync(keyPrefix: null, CancellationToken.None)).Should().Be(2);
        (await store.GetStatsAsync(CancellationToken.None)).Entries.Should().Be(0);
    }

    [Fact]
    public async Task Stats_report_entries_and_approximate_bytes()
    {
        var store = CreateStore(out _);
        await store.SetAsync("tg:cache:tenant-a:1", Entry("tenant-a"), TimeSpan.FromHours(1), CancellationToken.None);

        var stats = await store.GetStatsAsync(CancellationToken.None);

        stats.Entries.Should().Be(1);
        stats.ApproximateBytes.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Oldest_entries_are_evicted_when_the_soft_cap_is_reached()
    {
        var store = new MemoryCacheStore(
            new CacheOptions { MemoryMaxEntries = 2 },
            () => Start);

        await store.SetAsync("a", Entry("tenant-a"), TimeSpan.FromHours(1), CancellationToken.None);
        await store.SetAsync("b", Entry("tenant-a"), TimeSpan.FromHours(1), CancellationToken.None);
        await store.SetAsync("c", Entry("tenant-a"), TimeSpan.FromHours(1), CancellationToken.None);

        var stats = await store.GetStatsAsync(CancellationToken.None);
        stats.Entries.Should().Be(2);
        (await store.GetAsync("a", CancellationToken.None)).Should().BeNull();
        (await store.GetAsync("c", CancellationToken.None)).Should().NotBeNull();
    }

    private static MemoryCacheStore CreateStore(out ManualClock clock)
    {
        clock = new ManualClock(Start);
        return new MemoryCacheStore(new CacheOptions(), clock.Now);
    }

    private static CacheEntry Entry(string tenantId) => new()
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

    private sealed class ManualClock
    {
        private DateTimeOffset _now;

        public ManualClock(DateTimeOffset now) => _now = now;

        public DateTimeOffset Now() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }
}
