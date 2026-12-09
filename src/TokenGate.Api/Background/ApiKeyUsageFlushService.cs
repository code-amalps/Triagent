using Microsoft.EntityFrameworkCore;
using TokenGate.Persistence;
using TokenGate.Persistence.Auth;

namespace TokenGate.Api.Background;

/// <summary>Persists batched <c>LastUsedAt</c> timestamps without blocking request handling.</summary>
public sealed class ApiKeyUsageFlushService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly ApiKeyUsageTracker _tracker;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ApiKeyUsageFlushService> _logger;

    public ApiKeyUsageFlushService(
        ApiKeyUsageTracker tracker,
        IServiceScopeFactory scopeFactory,
        ILogger<ApiKeyUsageFlushService> logger)
    {
        _tracker = tracker;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var pending = _tracker.Drain();
            if (pending.Count == 0)
            {
                continue;
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
                var ids = pending.Keys.ToList();
                var now = pending.Values.Max();

                await db.ApiKeys
                    .Where(x => ids.Contains(x.Id))
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(x => x.LastUsedAt, now),
                        stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Could not persist API key last-used timestamps.");
            }
        }
    }
}
