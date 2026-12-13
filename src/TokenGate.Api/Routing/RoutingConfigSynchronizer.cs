using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;
using TokenGate.Core.Routing;
using TokenGate.Persistence;

namespace TokenGate.Api.Routing;

/// <summary>
/// Keeps the in-process routing configuration consistent across replicas. Admin updates are
/// written to the <c>ConfigVersions</c> table before they are applied; every replica polls the
/// newest version and applies it when it changes. A failed poll keeps the last good config, so
/// a database blip cannot take routing down.
/// </summary>
public sealed class RoutingConfigSynchronizer : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly RoutingConfigStore _store;
    private readonly IConfiguration _configuration;
    private readonly ClusterOptions _options;
    private readonly ILogger<RoutingConfigSynchronizer> _logger;

    private long _lastSeenVersion = -1;

    public RoutingConfigSynchronizer(
        IServiceScopeFactory scopeFactory,
        RoutingConfigStore store,
        IConfiguration configuration,
        IOptions<ClusterOptions> options,
        ILogger<RoutingConfigSynchronizer> logger)
    {
        _scopeFactory = scopeFactory;
        _store = store;
        _configuration = configuration;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.ConfigSyncEnabled)
        {
            _logger.LogInformation("Routing configuration sync is disabled; this replica only sees local updates.");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.ConfigSyncSeconds));
        _logger.LogInformation(
            "Routing configuration sync is enabled; polling the database every {Seconds}s.",
            interval.TotalSeconds);

        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                await SyncOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Routing configuration sync failed; the current configuration stays in effect.");
            }
        }
        while (await WaitForNextTickAsync(timer, stoppingToken));
    }

    /// <summary>
    /// Applies the newest persisted routing version when it is newer than the last one seen.
    /// Public so the behaviour can be exercised without starting the host.
    /// </summary>
    public async Task<bool> SyncOnceAsync(CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        var latest = await db.ConfigVersions
            .AsNoTracking()
            .OrderByDescending(x => x.Version)
            .Select(x => new { x.Version, x.ConfigJson })
            .FirstOrDefaultAsync(cancellationToken);

        if (latest is null || latest.Version <= Interlocked.Read(ref _lastSeenVersion))
        {
            return false;
        }

        // Poisoned rows (invalid JSON or failing validation) are marked as seen so every poll
        // does not retry them; the previous good configuration stays live.
        Interlocked.Exchange(ref _lastSeenVersion, latest.Version);

        var config = TryDeserialize(latest.ConfigJson, latest.Version);
        if (config is null)
        {
            return false;
        }

        config.NormalizeComparers();
        var allowedHosts = _configuration.GetSection("Providers:AllowedHosts").Get<string[]>() ?? [];
        var errors = RoutingConfigValidator.Validate(config, allowedHosts);
        if (errors.Count > 0)
        {
            _logger.LogWarning(
                "Routing version {Version} failed validation ({Errors}); keeping the current configuration.",
                latest.Version,
                string.Join("; ", errors));
            return false;
        }

        _store.Apply(config, latest.Version);
        _logger.LogInformation(
            "Applied routing configuration version {Version} from the database.",
            latest.Version);
        return true;
    }

    private RoutingOptions? TryDeserialize(string json, long version)
    {
        try
        {
            return JsonSerializer.Deserialize<RoutingOptions>(json, JsonDefaults.Api);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(
                ex,
                "Routing version {Version} is not valid JSON; keeping the current configuration.",
                version);
            return null;
        }
    }

    private static async Task<bool> WaitForNextTickAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
