using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TokenGate.Core.Configuration;

namespace TokenGate.Persistence.Metering;

/// <summary>Periodically deletes redacted payloads whose retention window has elapsed.</summary>
public sealed class PayloadRetentionService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptions<PayloadLoggingOptions> _options;
    private readonly ILogger<PayloadRetentionService> _logger;

    public PayloadRetentionService(
        IServiceScopeFactory scopeFactory,
        IOptions<PayloadLoggingOptions> options,
        ILogger<PayloadRetentionService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(15);
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
                var deleted = await DeleteExpiredAsync(db, DateTimeOffset.UtcNow, stoppingToken);
                if (deleted > 0)
                {
                    _logger.LogInformation(
                        "Retention deleted {Count} expired request payloads (default retention {Days} days).",
                        deleted,
                        _options.Value.RetentionDays);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Payload retention pass failed; it will retry on the next interval.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Deletes expired payloads. Exposed for tests and for an on-demand admin purge.</summary>
    public static Task<int> DeleteExpiredAsync(
        TokenGateDbContext db,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        db.RequestPayloads
            .Where(payload => payload.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken);
}
