using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TokenGate.Api.Routing;
using TokenGate.Core.Configuration;
using TokenGate.Core.Metering;
using TokenGate.Core.Models;
using TokenGate.Persistence;
using TokenGate.Persistence.Entities;
using TokenGate.Persistence.Metering;

namespace TokenGate.Api.Tests;

/// <summary>
/// Behaviour that must hold when two gateway replicas share one database: routing updates
/// propagate without a restart, and the metering writer is idempotent per request ULID.
/// </summary>
public sealed class MultiInstanceTests
{
    [Fact]
    public async Task Duplicate_request_rows_are_written_once_and_do_not_discard_the_batch()
    {
        var (provider, path) = await CreateDatabaseAsync();
        try
        {
            var writer = new ChannelRequestRecordWriter(
                provider.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<ChannelRequestRecordWriter>.Instance,
                queueCapacity: 100,
                batchSize: 200);

            var existing = NewRecord();
            using (var seedScope = provider.CreateScope())
            {
                var seedDb = seedScope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
                seedDb.Requests.Add(existing);
                await seedDb.SaveChangesAsync();
            }

            var replay = NewRecord(existing.Id);
            var fresh = NewRecord();
            writer.TryEnqueue(replay).Should().BeTrue();
            writer.TryEnqueue(fresh).Should().BeTrue();

            await writer.StartAsync(CancellationToken.None);
            try
            {
                await WaitForAsync(() =>
                {
                    var stats = writer.GetStats();
                    return stats.Written + stats.Failed == 2;
                });
            }
            finally
            {
                await writer.StopAsync(CancellationToken.None);
            }

            var final = writer.GetStats();
            final.Enqueued.Should().Be(2);
            final.Written.Should().Be(1);
            final.Failed.Should().Be(1);

            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
            (await db.Requests.AsNoTracking().CountAsync()).Should().Be(2);
        }
        finally
        {
            await DisposeDatabaseAsync(provider, path);
        }
    }

    [Fact]
    public async Task Synchronizer_applies_the_newest_persisted_routing_version_once()
    {
        var (provider, path) = await CreateDatabaseAsync();
        try
        {
            var store = NewStore();
            var synchronizer = NewSynchronizer(provider, store);

            await InsertVersionAsync(provider, 7, NewRoutingConfig("tg-sync"));

            (await synchronizer.SyncOnceAsync()).Should().BeTrue();
            store.Version.Should().Be(7);
            store.Current.Aliases.Should().ContainKey("tg-sync");

            (await synchronizer.SyncOnceAsync()).Should().BeFalse();
        }
        finally
        {
            await DisposeDatabaseAsync(provider, path);
        }
    }

    [Fact]
    public async Task Two_replicas_converge_and_a_poisoned_version_does_not_break_routing()
    {
        var (provider, path) = await CreateDatabaseAsync();
        try
        {
            var storeA = NewStore();
            var storeB = NewStore();
            var replicaA = NewSynchronizer(provider, storeA);
            var replicaB = NewSynchronizer(provider, storeB);

            await InsertVersionAsync(provider, 1, NewRoutingConfig("tg-first"));
            (await replicaA.SyncOnceAsync()).Should().BeTrue();
            (await replicaB.SyncOnceAsync()).Should().BeTrue();
            storeA.Current.Aliases.Should().ContainKey("tg-first");
            storeB.Current.Aliases.Should().ContainKey("tg-first");

            // A malformed row must be skipped, not applied and not retried forever.
            await InsertVersionAsync(provider, 2, "{ this is not json");
            (await replicaA.SyncOnceAsync()).Should().BeFalse();
            storeA.Version.Should().Be(1);
            storeA.Current.Aliases.Should().ContainKey("tg-first");

            await InsertVersionAsync(provider, 3, NewRoutingConfig("tg-third"));
            (await replicaA.SyncOnceAsync()).Should().BeTrue();
            (await replicaB.SyncOnceAsync()).Should().BeTrue();
            storeA.Version.Should().Be(3);
            storeB.Version.Should().Be(3);
            storeA.Current.Aliases.Should().ContainKey("tg-third");
            storeB.Current.Aliases.Should().ContainKey("tg-third");
            storeA.Current.Aliases.Should().NotContainKey("tg-first");
            storeB.Current.Aliases.Should().NotContainKey("tg-first");
        }
        finally
        {
            await DisposeDatabaseAsync(provider, path);
        }
    }

    private static RoutingConfigStore NewStore() =>
        new(new TestOptionsMonitor<RoutingOptions>(new RoutingOptions()), NullLogger<RoutingConfigStore>.Instance);

    private static RoutingConfigSynchronizer NewSynchronizer(ServiceProvider provider, RoutingConfigStore store)
    {
        var configuration = new ConfigurationBuilder().Build();
        return new RoutingConfigSynchronizer(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store,
            configuration,
            Options.Create(new ClusterOptions { ConfigSyncEnabled = true, ConfigSyncSeconds = 1 }),
            NullLogger<RoutingConfigSynchronizer>.Instance);
    }

    private static RoutingOptions NewRoutingConfig(string alias)
    {
        var config = new RoutingOptions();
        config.Deployments["mock-small"] = new DeploymentConfig
        {
            Provider = "mock",
            Model = "mock-small",
            Price = new PriceConfig { InPer1M = 0.15m, OutPer1M = 0.60m }
        };
        config.Aliases[alias] = new AliasConfig { Chain = ["mock-small"] };
        return config;
    }

    private static RequestRecord NewRecord(string? id = null) => new()
    {
        Id = id ?? Guid.NewGuid().ToString("N")[..26],
        TenantId = "01JDEV0000000000000000000",
        KeyId = "test-key",
        RequestedModel = "tg-sync",
        CacheStatus = CacheStatuses.Miss,
        StatusCode = 200
    };

    private static async Task InsertVersionAsync(ServiceProvider provider, long version, object config)
    {
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        db.ConfigVersions.Add(new ConfigVersion
        {
            Version = version,
            ConfigJson = config as string ?? JsonSerializer.Serialize(config, JsonDefaults.Api),
            CreatedBy = "multi-instance-test"
        });
        await db.SaveChangesAsync();
    }

    private static async Task<(ServiceProvider Provider, string Path)> CreateDatabaseAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tokengate-multi-{Guid.NewGuid():N}.db");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<TokenGateDbContext>(options => options.UseSqlite($"Data Source={path}"));
        services.Configure<RoutingOptions>(_ => { });
        services.Configure<ClusterOptions>(_ => { });

        var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        await db.Database.EnsureCreatedAsync();
        return (provider, path);
    }

    private static async Task DisposeDatabaseAsync(ServiceProvider provider, string path)
    {
        await provider.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Windows can keep the handle briefly; a leftover temp file is harmless.
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new Xunit.Sdk.XunitException("Timed out waiting for the metering writer.");
    }

    private sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue { get; } = value;

        public T Get(string? name) => CurrentValue;

        public IDisposable OnChange(Action<T, string?> listener) => NoopDisposable.Instance;

        private sealed class NoopDisposable : IDisposable
        {
            public static readonly NoopDisposable Instance = new();

            public void Dispose()
            {
            }
        }
    }
}
