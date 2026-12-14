using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TokenGate.Core.Auth;
using TokenGate.Core.Budgets;
using TokenGate.Core.Configuration;
using TokenGate.Core.Metering;
using TokenGate.Core.Pricing;
using TokenGate.Persistence.Admin;
using TokenGate.Persistence.Auth;
using TokenGate.Persistence.Budgets;
using TokenGate.Persistence.Metering;
using TokenGate.Persistence.Pricing;

namespace TokenGate.Persistence;

/// <summary>Registers the persistence stack: EF Core, pricing, keys and the metering writer.</summary>
public static class PersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddTokenGatePersistence(
        this IServiceCollection services)
    {
        services.AddDbContext<TokenGateDbContext>((sp, builder) =>
        {
            var options = sp.GetRequiredService<IOptions<DatabaseOptions>>().Value;
            if (string.Equals(options.Provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
            {
                // SQLite and SQL Server migrations are provider-specific, so SQL Server keeps its
                // own migration set in a separate assembly. The assembly is referenced by the API
                // so it is always present in the published output.
                builder.UseSqlServer(
                    options.ConnectionString,
                    sql => sql.MigrationsAssembly("TokenGate.Persistence.SqlServer"));
                return;
            }

            EnsureSqliteDirectory(options.ConnectionString);
            builder.UseSqlite(options.ConnectionString);
        });

        services.AddScoped<AdminQueryService>();
        services.AddScoped<IBudgetStore, EfBudgetStore>();
        services.AddScoped<ISpendReconciler, EfSpendReconciler>();
        services.AddSingleton<EfPricingCatalog>();
        services.AddSingleton<IPricingCatalog>(sp => sp.GetRequiredService<EfPricingCatalog>());
        services.AddSingleton<EfApiKeyStore>();
        services.AddSingleton<IApiKeyStore>(sp => sp.GetRequiredService<EfApiKeyStore>());

        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<DatabaseOptions>>().Value;
            return new ChannelRequestRecordWriter(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ChannelRequestRecordWriter>>(),
                options.WriterQueueCapacity,
                options.WriterBatchSize);
        });
        services.AddSingleton<IRequestRecordWriter>(sp => sp.GetRequiredService<ChannelRequestRecordWriter>());
        services.AddHostedService(sp => sp.GetRequiredService<ChannelRequestRecordWriter>());

        services.AddSingleton(sp => new ChannelRequestPayloadWriter(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ChannelRequestPayloadWriter>>()));
        services.AddSingleton<IRequestPayloadWriter>(sp => sp.GetRequiredService<ChannelRequestPayloadWriter>());
        services.AddHostedService(sp => sp.GetRequiredService<ChannelRequestPayloadWriter>());
        services.AddHostedService<PayloadRetentionService>();

        return services;
    }

    private static void EnsureSqliteDirectory(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        var dataSource = builder.DataSource;
        if (string.IsNullOrWhiteSpace(dataSource) ||
            dataSource == ":memory:" ||
            dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(dataSource));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}
