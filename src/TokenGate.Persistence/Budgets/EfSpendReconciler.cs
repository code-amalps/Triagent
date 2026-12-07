using Microsoft.EntityFrameworkCore;
using TokenGate.Core.Budgets;

namespace TokenGate.Persistence.Budgets;

/// <summary>Rebuilds a budget period's spend from persisted request records.</summary>
public sealed class EfSpendReconciler : ISpendReconciler
{
    private readonly TokenGateDbContext _db;

    public EfSpendReconciler(TokenGateDbContext db) => _db = db;

    public async Task<decimal> GetSpentAsync(
        BudgetDefinition budget,
        string period,
        CancellationToken cancellationToken)
    {
        var (start, end) = BudgetPeriod.Range(period);

        var query = _db.Requests
            .AsNoTracking()
            .Where(x => x.TenantId == budget.TenantId && x.CreatedAt >= start && x.CreatedAt < end);

        if (budget.TeamId is not null)
        {
            query = query.Where(x => x.TeamId == budget.TeamId);
        }

        if (budget.App is not null)
        {
            query = query.Where(x => x.App == budget.App);
        }

        return await query.SumAsync(x => (decimal?)x.CostUsd, cancellationToken) ?? 0m;
    }
}
