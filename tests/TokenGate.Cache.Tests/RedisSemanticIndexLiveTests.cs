using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using TokenGate.Cache;
using TokenGate.Core;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache.Tests;

/// <summary>
/// Live Redis Stack (RediSearch HNSW) round trip. It requires Docker and is opt-in so the normal
/// unit-test run stays fast and offline: set TOKENGATE_REDIS_STACK_TEST=1 or run
/// ./scripts/verify-local.ps1.
/// </summary>
public sealed class RedisSemanticIndexLiveTests
{
    private const string RedisStackImage = "redis/redis-stack-server:7.4.0-v8";

    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Redis_stack_hnsw_index_round_trips_and_isolates_tenant_and_scope()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable("TOKENGATE_REDIS_STACK_TEST"),
                "1",
                StringComparison.Ordinal))
        {
            return;
        }

        await using var container = new ContainerBuilder(RedisStackImage)
            .WithPortBinding(6379, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("redis-cli", "ping"))
            .Build();

        await container.StartAsync();

        var redis = new RedisOptions
        {
            Enabled = true,
            ConnectionString = $"{container.Hostname}:{container.GetMappedPublicPort(6379)},abortConnect=false"
        };
        var cache = new CacheOptions
        {
            OperationTimeoutMs = 2_000,
            SemanticTimeoutMs = 2_000
        };
        var index = new RedisSemanticIndex(redis, cache, NullLogger<RedisSemanticIndex>.Instance);

        var vector = new float[16];
        vector[0] = 1f;
        var query = new float[16];
        query[0] = 0.98f;
        query[1] = 0.2f;

        var entry = new SemanticIndexEntry(
            Ulid.NewUlid(),
            "tenant-a",
            "scope-a",
            "numeric-a",
            vector,
            new CacheEntry
            {
                TenantId = "tenant-a",
                Deployment = "mock-small",
                Response = new ChatCompletionResponse
                {
                    Choices = [new ChatChoice { Message = ChatMessage.Text("assistant", "cached answer") }],
                    Usage = new Usage { PromptTokens = 10, CompletionTokens = 5, TotalTokens = 15 }
                }
            },
            Now);

        await index.AddAsync(entry, TimeSpan.FromHours(1), CancellationToken.None);

        var match = await index.SearchAsync("tenant-a", "scope-a", query, CancellationToken.None);
        match.Should().NotBeNull();
        match!.Similarity.Should().BeGreaterThan(0.9d);
        match.Entry.Cache.Response.Choices[0].Message.GetText().Should().Be("cached answer");
        match.Entry.Cache.TenantId.Should().Be("tenant-a");

        (await index.SearchAsync("tenant-b", "scope-a", query, CancellationToken.None)).Should().BeNull();
        (await index.SearchAsync("tenant-a", "scope-b", query, CancellationToken.None)).Should().BeNull();

        var stats = await index.GetStatsAsync(CancellationToken.None);
        stats.Provider.Should().Be("RedisStack");
        stats.Entries.Should().Be(1);

        (await index.PurgeAsync("tenant-a", CancellationToken.None)).Should().Be(1);
        (await index.SearchAsync("tenant-a", "scope-a", query, CancellationToken.None)).Should().BeNull();
    }
}
