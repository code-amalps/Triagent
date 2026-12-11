using FluentAssertions;
using TokenGate.Cache;
using TokenGate.Core;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache.Tests;

public sealed class MemorySemanticIndexTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Search_is_scoped_by_tenant_and_scope_hash()
    {
        var now = Now;
        var index = new MemorySemanticIndex(Options(), () => now);
        var vector = new DeterministicEmbedder().Embed("reset password");
        var entry = Entry("tenant-a", "scope-a", vector);
        await index.AddAsync(entry, TimeSpan.FromHours(1), CancellationToken.None);

        (await index.SearchAsync("tenant-a", "scope-a", vector, CancellationToken.None))!.Similarity
            .Should().BeApproximately(1d, 1e-5);
        (await index.SearchAsync("tenant-b", "scope-a", vector, CancellationToken.None)).Should().BeNull();
        (await index.SearchAsync("tenant-a", "scope-b", vector, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Expired_entries_are_not_returned_and_are_pruned()
    {
        var now = Now;
        var index = new MemorySemanticIndex(Options(), () => now);
        var vector = new DeterministicEmbedder().Embed("reset password");
        await index.AddAsync(Entry("tenant-a", "scope-a", vector), TimeSpan.FromMinutes(1), CancellationToken.None);

        now = now.AddMinutes(2);
        (await index.SearchAsync("tenant-a", "scope-a", vector, CancellationToken.None)).Should().BeNull();
        (await index.GetStatsAsync(CancellationToken.None)).Entries.Should().Be(0);
    }

    [Fact]
    public async Task Purge_can_target_one_tenant_or_everything()
    {
        var index = new MemorySemanticIndex(Options());
        var vector = new DeterministicEmbedder().Embed("reset password");
        await index.AddAsync(Entry("tenant-a", "scope", vector), TimeSpan.FromHours(1), CancellationToken.None);
        await index.AddAsync(Entry("tenant-b", "scope", vector), TimeSpan.FromHours(1), CancellationToken.None);

        (await index.PurgeAsync("tenant-a", CancellationToken.None)).Should().Be(1);
        (await index.GetStatsAsync(CancellationToken.None)).Entries.Should().Be(1);
        (await index.PurgeAsync(null, CancellationToken.None)).Should().Be(1);
        (await index.GetStatsAsync(CancellationToken.None)).Entries.Should().Be(0);
    }

    [Fact]
    public async Task Store_size_is_bounded()
    {
        var options = Options();
        options.SemanticMaxEntries = 3;
        var index = new MemorySemanticIndex(options);
        var vector = new DeterministicEmbedder().Embed("reset password");

        for (var i = 0; i < 6; i++)
        {
            await index.AddAsync(Entry($"tenant-{i}", "scope", vector), TimeSpan.FromHours(1), CancellationToken.None);
        }

        (await index.GetStatsAsync(CancellationToken.None)).Entries.Should().BeLessThanOrEqualTo(3);
    }

    [Fact]
    public async Task Stats_report_entries_and_approximate_bytes()
    {
        var index = new MemorySemanticIndex(Options());
        var vector = new DeterministicEmbedder().Embed("reset password");
        await index.AddAsync(Entry("tenant-a", "scope", vector), TimeSpan.FromHours(1), CancellationToken.None);

        var stats = await index.GetStatsAsync(CancellationToken.None);
        stats.Provider.Should().Be("Memory");
        stats.Entries.Should().Be(1);
        stats.ApproximateBytes.Should().BeGreaterThan(0);
    }

    private static CacheOptions Options() => new()
    {
        SemanticEnabled = true,
        SemanticMaxEntries = 10
    };

    private static SemanticIndexEntry Entry(string tenant, string scope, float[] vector) => new(
        Ulid.NewUlid(),
        tenant,
        scope,
        "numeric",
        vector,
        new CacheEntry
        {
            TenantId = tenant,
            Deployment = "mock-small",
            Response = new ChatCompletionResponse
            {
                Choices = [new ChatChoice { Message = ChatMessage.Text("assistant", "answer") }],
                Usage = new Usage { PromptTokens = 10, CompletionTokens = 5, TotalTokens = 15 }
            }
        },
        Now);
}
