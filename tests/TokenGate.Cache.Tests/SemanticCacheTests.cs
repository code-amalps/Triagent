using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using TokenGate.Cache;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache.Tests;

public sealed class SemanticCacheTests
{
    private static readonly TimeSpan OneHour = TimeSpan.FromHours(1);

    [Fact]
    public async Task A_paraphrase_is_reused_with_the_configured_threshold()
    {
        var cache = Create(out var metrics, threshold: 0.9);
        var first = Request("How do I reset my password?");
        await cache.StoreAsync(Tenant, "mock-small", first, Entry(), CancellationToken.None);

        var hit = await cache.LookupAsync(Tenant, "mock-small", Request("Please change my passcode."), CancellationToken.None);

        hit.Should().NotBeNull();
        hit!.Similarity.Should().BeGreaterThan(0.9);
        hit.Entry.Response.Choices[0].Message.GetText().Should().Be("answer");
        metrics.Snapshot().Hits.Should().Be(1);
    }

    [Fact]
    public async Task A_candidate_below_the_threshold_is_not_reused()
    {
        var cache = Create(out var metrics, threshold: 0.99);
        await cache.StoreAsync(Tenant, "mock-small", Request("How do I reset my password?"), Entry(), CancellationToken.None);

        var hit = await cache.LookupAsync(Tenant, "mock-small", Request("How do I update my PIN?"), CancellationToken.None);

        hit.Should().BeNull();
        metrics.Snapshot().Misses.Should().Be(1);
    }

    [Fact]
    public async Task A_different_number_is_rejected_by_the_guard()
    {
        var cache = Create(out _, threshold: 0.5);
        await cache.StoreAsync(Tenant, "mock-small", Request("Cancel order 100"), Entry(), CancellationToken.None);

        var hit = await cache.LookupAsync(Tenant, "mock-small", Request("Cancel order 200"), CancellationToken.None);

        hit.Should().BeNull();
    }

    [Fact]
    public async Task A_different_tenant_or_system_prompt_never_matches()
    {
        var cache = Create(out _, threshold: 0.5);
        var stored = Request("How do I reset my password?");
        stored.Messages.Insert(0, ChatMessage.Text("system", "support"));
        await cache.StoreAsync(Tenant, "mock-small", stored, Entry(), CancellationToken.None);

        var otherTenant = Request("How do I reset my password?");
        otherTenant.Messages.Insert(0, ChatMessage.Text("system", "support"));
        (await cache.LookupAsync("other-tenant", "mock-small", otherTenant, CancellationToken.None))
            .Should().BeNull();

        var otherScope = Request("How do I reset my password?");
        otherScope.Messages.Insert(0, ChatMessage.Text("system", "billing"));
        (await cache.LookupAsync(Tenant, "mock-small", otherScope, CancellationToken.None))
            .Should().BeNull();
    }

    [Fact]
    public async Task A_broken_embedder_fails_open()
    {
        var options = Options(threshold: 0.9);
        var cache = new SemanticCache(
            new ThrowingEmbedder(),
            new MemorySemanticIndex(options),
            options,
            new SemanticMetrics(),
            NullLogger<SemanticCache>.Instance);

        var hit = await cache.LookupAsync(Tenant, "mock-small", Request("reset password"), CancellationToken.None);
        hit.Should().BeNull();
    }

    [Fact]
    public async Task Per_route_threshold_overrides_the_default()
    {
        var options = Options(threshold: 0.99);
        options.SemanticThresholds["mock-small"] = 0.5;
        var cache = new SemanticCache(
            new DeterministicEmbedder(),
            new MemorySemanticIndex(options),
            options,
            new SemanticMetrics(),
            NullLogger<SemanticCache>.Instance);

        await cache.StoreAsync(Tenant, "mock-small", Request("How do I reset my password?"), Entry(), CancellationToken.None);
        var hit = await cache.LookupAsync(Tenant, "mock-small", Request("Please change my passcode."), CancellationToken.None);
        hit.Should().NotBeNull();
        cache.GetThreshold("mock-small").Should().Be(0.5);
        cache.GetThreshold("mock-large").Should().Be(0.99);
    }

    [Fact]
    public async Task Stats_and_purge_include_the_index()
    {
        var cache = Create(out _, threshold: 0.9);
        await cache.StoreAsync(Tenant, "mock-small", Request("How do I reset my password?"), Entry(), CancellationToken.None);

        var stats = await cache.GetStatsAsync(CancellationToken.None);
        stats.Entries.Should().Be(1);
        stats.Stores.Should().Be(1);

        (await cache.PurgeAsync(Tenant, CancellationToken.None)).Should().Be(1);
        (await cache.GetStatsAsync(CancellationToken.None)).Entries.Should().Be(0);
    }

    [Theory]
    [InlineData("bypass", false)]
    [InlineData(null, true)]
    [InlineData("refresh", true)]
    public void Eligibility_respects_the_cache_directive(string? directive, bool expected)
    {
        var cache = Create(out _, threshold: 0.9);
        cache.IsEligible(Request("How do I reset my password?", temperature: 0), directive).Should().Be(expected);
    }

    private const string Tenant = "01JDEV0000000000000000000";

    private static SemanticCache Create(out SemanticMetrics metrics, double threshold)
    {
        var options = Options(threshold);
        metrics = new SemanticMetrics();
        return new SemanticCache(
            new DeterministicEmbedder(),
            new MemorySemanticIndex(options),
            options,
            metrics,
            NullLogger<SemanticCache>.Instance);
    }

    private static CacheOptions Options(double threshold) => new()
    {
        Enabled = true,
        SemanticEnabled = true,
        MaxTemperature = 0.2,
        SemanticThreshold = threshold,
        SemanticMaxEntries = 100
    };

    private static ChatRequest Request(string text, double temperature = 0) => new()
    {
        Model = "mock-small",
        Temperature = temperature,
        Messages = [ChatMessage.Text("user", text)]
    };

    private static CacheEntry Entry() => new()
    {
        TenantId = Tenant,
        Deployment = "mock-small",
        Response = new ChatCompletionResponse
        {
            Choices = [new ChatChoice { Message = ChatMessage.Text("assistant", "answer"), FinishReason = "stop" }],
            Usage = new Usage { PromptTokens = 10, CompletionTokens = 5, TotalTokens = 15 }
        },
        TokensSaved = 15,
        CostAvoidedUsd = 0.001m
    };

    private sealed class ThrowingEmbedder : IEmbedder
    {
        public string Name => "throwing";

        public int Dimensions => 256;

        public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken) =>
            Task.FromException<float[]>(new InvalidOperationException("embedding unavailable"));
    }
}
