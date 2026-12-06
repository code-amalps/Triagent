using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace TokenGate.Api.Tests.Fixtures;

/// <summary>
/// Hosts the API with an isolated SQLite database per test class. Mock latency is disabled
/// so metering tests exercise the gateway rather than simulated provider time.
/// </summary>
public sealed class TokenGateApiFactory : WebApplicationFactory<Program>
{
    public const string TenantKey = "tg_live_dev_only_change_me";
    public const string AdminKey = "tg_admin_dev_only_change_me";
    public const string TenantId = "01JDEV0000000000000000000";

    private readonly string _databasePath;

    public TokenGateApiFactory()
        : this(corruptDatabase: false)
    {
    }

    private TokenGateApiFactory(bool corruptDatabase)
    {
        _databasePath = Path.Combine(
            Path.GetTempPath(),
            "tokengate-tests",
            $"tokengate-{Guid.NewGuid():N}.db");

        if (corruptDatabase)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
            File.WriteAllText(_databasePath, "this is not a sqlite database");
        }
    }

    public string DatabasePath => _databasePath;

    /// <summary>Creates a factory whose SQLite file is not a valid database.</summary>
    public static TokenGateApiFactory CreateWithCorruptDatabase() => new(corruptDatabase: true);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Provider"] = "Sqlite",
                ["Database:ConnectionString"] = $"Data Source={_databasePath}",
                ["Database:AutoMigrate"] = "true",
                ["Database:WriterBatchSize"] = "200",
                ["Database:WriterQueueCapacity"] = "10000",
                ["Providers:Mock:DefaultLatencyMs"] = "0",
                ["Providers:Mock:StreamChunkDelayMs"] = "0",
                ["Auth:DevTenantKey"] = TenantKey,
                ["Auth:DevAdminKey"] = AdminKey,
                ["Auth:DevTenantId"] = TenantId,
                ["Auth:DevTenantName"] = "Demo",
                ["Auth:UserHashSecret"] = "test-secret"
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (!disposing)
        {
            return;
        }

        foreach (var path in new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm" })
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
                // The test process can still hold the file briefly; temp files are disposable.
            }
        }
    }
}
