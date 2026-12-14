using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TokenGate.Api.Operations;
using TokenGate.Core.Configuration;
using TokenGate.Persistence;
using TokenGate.Persistence.Entities;

namespace TokenGate.Api.Tests;

public sealed class DatabaseOperationTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "tokengate-backup-tests",
        Guid.NewGuid().ToString("N"));

    public DatabaseOperationTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task Sqlite_backup_and_restore_preserve_rows()
    {
        var database = Path.Combine(_directory, "live.db");
        var backup = Path.Combine(_directory, "backup.db");
        await using var provider = BuildProvider(database);

        await DatabaseInitializer.MigrateAsync(provider, failFast: true);
        await SeedPriceAsync(provider, "tg-preserved");

        await DatabaseOperations.BackupAsync(provider, backup, force: false);
        File.Exists(backup).Should().BeTrue();

        await DeletePricesAsync(provider);
        (await CountPricesAsync(provider)).Should().Be(0);

        await DatabaseOperations.RestoreAsync(provider, backup, confirmed: true);

        var restored = await ReadPricesAsync(provider);
        restored.Should().Contain(row => row.Deployment == "tg-preserved");
    }

    [Fact]
    public async Task A_backup_is_not_overwritten_without_force()
    {
        var database = Path.Combine(_directory, "live.db");
        var backup = Path.Combine(_directory, "backup.db");
        await using var provider = BuildProvider(database);
        await DatabaseInitializer.MigrateAsync(provider, failFast: true);
        await DatabaseOperations.BackupAsync(provider, backup, force: false);

        var act = async () => await DatabaseOperations.BackupAsync(provider, backup, force: false);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already exists*");
    }

    [Fact]
    public async Task A_corrupt_backup_is_rejected_before_the_live_database_is_replaced()
    {
        var database = Path.Combine(_directory, "live.db");
        var corrupt = Path.Combine(_directory, "corrupt.db");
        await using var provider = BuildProvider(database);
        await DatabaseInitializer.MigrateAsync(provider, failFast: true);
        await SeedPriceAsync(provider, "tg-still-here");
        await File.WriteAllTextAsync(corrupt, "this is not a sqlite database");

        var act = async () => await DatabaseOperations.RestoreAsync(provider, corrupt, confirmed: true);

        await act.Should().ThrowAsync<Exception>();
        var prices = await ReadPricesAsync(provider);
        prices.Should().Contain(row => row.Deployment == "tg-still-here");
    }

    [Fact]
    public async Task Restore_requires_explicit_confirmation()
    {
        var database = Path.Combine(_directory, "live.db");
        var backup = Path.Combine(_directory, "backup.db");
        await using var provider = BuildProvider(database);
        await DatabaseInitializer.MigrateAsync(provider, failFast: true);
        await DatabaseOperations.BackupAsync(provider, backup, force: false);

        var act = async () => await DatabaseOperations.RestoreAsync(provider, backup, confirmed: false);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*--yes*");
    }

    private static ServiceProvider BuildProvider(string databasePath)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
        services.Configure<DatabaseOptions>(options =>
        {
            options.Provider = "Sqlite";
            options.ConnectionString = $"Data Source={databasePath}";
        });
        services.AddTokenGatePersistence();
        return services.BuildServiceProvider();
    }

    private static async Task SeedPriceAsync(IServiceProvider provider, string deployment)
    {
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        db.Prices.Add(new PriceEntity
        {
            Deployment = deployment,
            InPer1MUsd = 1m,
            OutPer1MUsd = 2m,
            EffectiveFrom = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task DeletePricesAsync(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        db.Prices.RemoveRange(db.Prices);
        await db.SaveChangesAsync();
    }

    private static async Task<int> CountPricesAsync(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        return await db.Prices.CountAsync();
    }

    private static async Task<List<PriceEntity>> ReadPricesAsync(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        return await db.Prices.AsNoTracking().ToListAsync();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A locked SQLite file would be a real failure, but the OS releases it shortly.
        }
    }
}
