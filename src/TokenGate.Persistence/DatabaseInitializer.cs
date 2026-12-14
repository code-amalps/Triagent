using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TokenGate.Core.Configuration;

namespace TokenGate.Persistence;

/// <summary>Creates or migrates the schema on startup. Failures never stop the gateway.</summary>
public static class DatabaseInitializer
{
    /// <summary>
    /// Applies migrations when <see cref="DatabaseOptions.AutoMigrate"/> is enabled. Used by the
    /// API at startup: a failure is logged and the gateway continues to fail open.
    /// </summary>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var options = services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        if (!options.AutoMigrate)
        {
            return;
        }

        await MigrateAsync(services, failFast: false, cancellationToken);
    }

    /// <summary>
    /// Applies every pending migration. <paramref name="failFast"/> is used by the <c>--migrate</c>
    /// job so a failed deployment stops before the API replicas start.
    /// </summary>
    public static async Task MigrateAsync(
        IServiceProvider services,
        bool failFast,
        CancellationToken cancellationToken = default)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("TokenGate.Database");

        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();

            await db.Database.MigrateAsync(cancellationToken);
            if (db.Database.IsSqlite())
            {
                await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
            }

            logger.LogInformation("Database schema is up to date.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Database migration failed.");
            if (failFast)
            {
                throw;
            }

            logger.LogWarning("The gateway will run with telemetry failing open.");
        }
    }
}
