using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Triagent.Application.Jobs;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Worker;

/// <summary>
/// Periodically enqueues tenant-scoped ExpireApprovals jobs for tenants that have pending approvals past their expiry.
/// Interval is configured with Approvals:ExpiryScanIntervalSeconds (default 60; 0 disables the scheduler).
/// </summary>
public sealed class ApprovalExpiryScheduler(IServiceScopeFactory scopeFactory, IConfiguration configuration, TimeProvider timeProvider,
    ILogger<ApprovalExpiryScheduler> logger) : BackgroundService
{
    public const string IntervalConfigurationKey = "Approvals:ExpiryScanIntervalSeconds";
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = ReadInterval();
        if (interval is null)
        {
            logger.LogInformation("Approval expiry scheduler is disabled by configuration.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ScanAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError("Approval expiry scan failed ({ExceptionType}); scheduler will retry.", exception.GetType().Name);
            }

            try
            {
                await Task.Delay(interval.Value, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    public async Task ScanAsync(CancellationToken cancellationToken)
    {
        List<Guid> tenantIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
            tenantIds = await db.Tenants.AsNoTracking().Select(tenant => tenant.Id).ToListAsync(cancellationToken);
        }

        var now = timeProvider.GetUtcNow();
        foreach (var tenantId in tenantIds)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            using var tenant = scope.ServiceProvider.GetRequiredService<IJobTenantScope>().Begin(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
            var hasExpired = await db.Approvals.AsNoTracking()
                .AnyAsync(approval => approval.Status == "Pending" && approval.ExpiresAt <= now, cancellationToken);
            if (!hasExpired) continue;
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            await queue.EnqueueAsync(tenantId, ExpireApprovalsJobHandler.Type, "{}", $"approval-expiry-{tenantId:N}",
                cancellationToken: cancellationToken);
            logger.LogInformation("Enqueued ExpireApprovals job for tenant {TenantId}.", tenantId);
        }
    }

    private TimeSpan? ReadInterval()
    {
        var raw = configuration[IntervalConfigurationKey];
        if (string.IsNullOrWhiteSpace(raw)) return DefaultInterval;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) || seconds < 0)
        {
            logger.LogWarning("{Key} is invalid; using the default {Seconds} second interval.", IntervalConfigurationKey, DefaultInterval.TotalSeconds);
            return DefaultInterval;
        }
        return seconds == 0 ? null : TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 3600));
    }
}
