using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TokenGate.Core;
using TokenGate.Core.Budgets;
using TokenGate.Persistence.Entities;

namespace TokenGate.Persistence.Budgets;

/// <summary>EF-backed budget and alert storage.</summary>
public sealed class EfBudgetStore : IBudgetStore
{
    private readonly TokenGateDbContext _db;
    private readonly ILogger<EfBudgetStore> _logger;

    public EfBudgetStore(TokenGateDbContext db, ILogger<EfBudgetStore> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<IReadOnlyList<BudgetDefinition>> GetApplicableAsync(
        string tenantId,
        string? teamId,
        string? app,
        CancellationToken cancellationToken)
    {
        var rows = await _db.Budgets
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .ToListAsync(cancellationToken);

        return rows
            .Where(x =>
                (x.TeamId == null || string.Equals(x.TeamId, teamId, StringComparison.Ordinal)) &&
                (x.App == null || string.Equals(x.App, app, StringComparison.Ordinal)))
            .Select(Map)
            .ToList();
    }

    public async Task<IReadOnlyList<BudgetDefinition>> ListAsync(
        string tenantId,
        CancellationToken cancellationToken)
    {
        var rows = await _db.Budgets
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(cancellationToken);

        return rows.Select(Map).ToList();
    }

    public async Task<BudgetDefinition?> FindAsync(string id, CancellationToken cancellationToken)
    {
        var row = await _db.Budgets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        return row is null ? null : Map(row);
    }

    public async Task<BudgetDefinition> UpsertAsync(
        BudgetDefinition budget,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        BudgetEntity? entity = null;

        if (!string.IsNullOrWhiteSpace(budget.Id))
        {
            entity = await _db.Budgets.FirstOrDefaultAsync(x => x.Id == budget.Id, cancellationToken);
        }

        entity ??= await _db.Budgets.FirstOrDefaultAsync(
            x => x.TenantId == budget.TenantId && x.TeamId == budget.TeamId && x.App == budget.App,
            cancellationToken);

        if (entity is null)
        {
            entity = new BudgetEntity
            {
                Id = string.IsNullOrWhiteSpace(budget.Id) ? Ulid.NewUlid() : budget.Id,
                CreatedAt = now
            };
            _db.Budgets.Add(entity);
        }

        entity.TenantId = budget.TenantId;
        entity.TeamId = budget.TeamId;
        entity.App = budget.App;
        entity.MonthlyUsd = budget.MonthlyUsd;
        entity.SoftPercent = budget.SoftPercent;
        entity.HardLimit = budget.HardLimit;
        entity.UpdatedAt = now;

        await _db.SaveChangesAsync(cancellationToken);
        return Map(entity);
    }

    public async Task<bool> TryRecordAlertAsync(AlertRecord alert, CancellationToken cancellationToken)
    {
        var entity = new AlertEntity
        {
            Id = alert.Id,
            TenantId = alert.TenantId,
            BudgetId = alert.BudgetId,
            Type = alert.Type,
            ThresholdPercent = alert.ThresholdPercent,
            Period = alert.Period,
            Message = alert.Message,
            CreatedAt = alert.CreatedAt,
            Delivered = alert.Delivered,
            DeliveryError = alert.DeliveryError
        };

        _db.Alerts.Add(entity);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex)
        {
            // The unique index is the exactly-once guard across concurrent requests.
            _db.Entry(entity).State = EntityState.Detached;
            _logger.LogDebug(
                ex,
                "Alert {BudgetId}/{Period}/{Threshold} already exists.",
                alert.BudgetId,
                alert.Period,
                alert.ThresholdPercent);
            return false;
        }
    }

    public async Task UpdateAlertDeliveryAsync(
        string alertId,
        bool delivered,
        string? error,
        CancellationToken cancellationToken)
    {
        var entity = await _db.Alerts.FirstOrDefaultAsync(x => x.Id == alertId, cancellationToken);
        if (entity is null)
        {
            return;
        }

        entity.Delivered = delivered;
        entity.DeliveryError = error;
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AlertRecord>> ListAlertsAsync(
        string tenantId,
        int limit,
        CancellationToken cancellationToken)
    {
        var rows = await _db.Alerts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.CreatedAt)
            .Take(Math.Clamp(limit, 1, 500))
            .ToListAsync(cancellationToken);

        return rows
            .Select(x => new AlertRecord(
                x.Id,
                x.TenantId,
                x.BudgetId,
                x.Type,
                x.ThresholdPercent,
                x.Period,
                x.Message,
                x.CreatedAt,
                x.Delivered,
                x.DeliveryError))
            .ToList();
    }

    private static BudgetDefinition Map(BudgetEntity entity) => new(
        entity.Id,
        entity.TenantId,
        entity.TeamId,
        entity.App,
        entity.MonthlyUsd,
        entity.SoftPercent,
        entity.HardLimit,
        entity.CreatedAt,
        entity.UpdatedAt);
}
