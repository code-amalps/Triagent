using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TokenGate.Persistence;

namespace TokenGate.Api.Tests;

/// <summary>
/// The two providers keep separate migration sets because EF Core resolves column types at
/// migration-generation time. These tests pin the wiring without needing a SQL Server instance:
/// the SQL Server migration is rendered through the SQL Server SQL generator.
/// </summary>
public sealed class MigrationTests
{
    [Fact]
    public async Task Sqlite_migrations_apply_to_an_empty_database()
    {
        var path = Path.Combine(Path.GetTempPath(), "tokengate-migrations", $"{Guid.NewGuid():N}.db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        try
        {
            var options = new DbContextOptionsBuilder<TokenGateDbContext>()
                .UseSqlite($"Data Source={path}")
                .Options;

            await using (var db = new TokenGateDbContext(options))
            {
                await db.Database.MigrateAsync();
                var applied = await db.Database.GetAppliedMigrationsAsync();
                applied.Should().Contain("20261213075211_TeamKeyDeleteBehavior");
                applied.Should().Contain("20261205160440_InitialCreate");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void SqlServer_uses_its_own_migration_assembly()
    {
        var options = new DbContextOptionsBuilder<TokenGateDbContext>()
            .UseSqlServer(
                "Server=(localdb)\\MSSQLLocalDB;Database=TokenGateNeverConnects;Trusted_Connection=True",
                sql => sql.MigrationsAssembly("TokenGate.Persistence.SqlServer"))
            .Options;

        using var db = new TokenGateDbContext(options);
        var assembly = db.GetService<IMigrationsAssembly>();

        assembly.Migrations.Keys.Should().Contain("20261213075043_InitialSqlServer");
        assembly.Migrations.Keys.Should().NotContain(key => key.Contains("InitialCreate", StringComparison.Ordinal));
    }

    [Fact]
    public void SqlServer_migration_script_uses_sql_server_types_and_no_action_team_key()
    {
        var options = new DbContextOptionsBuilder<TokenGateDbContext>()
            .UseSqlServer(
                "Server=(localdb)\\MSSQLLocalDB;Database=TokenGateNeverConnects;Trusted_Connection=True",
                sql => sql.MigrationsAssembly("TokenGate.Persistence.SqlServer"))
            .Options;

        using var db = new TokenGateDbContext(options);
        var script = db.GetService<IMigrator>().GenerateScript();

        script.Should().Contain("CREATE TABLE [Requests]");
        script.Should().Contain("nvarchar(26)");
        script.Should().Contain("datetimeoffset");
        script.Should().NotContain("AUTOINCREMENT");
        script.Should().NotContain("Sqlite:Autoincrement");
        script.Should().Contain("FK_ApiKeys_Teams_TeamId");
        script.Should().NotContain("ON DELETE SET NULL");
    }
}
