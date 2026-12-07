using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TokenGate.Core.Auth;

namespace TokenGate.Core.Budgets;

/// <summary>
/// Process-wide record of spend keys already reconciled from persisted requests. Kept
/// separate from the scoped budget service so a restart is simulated by clearing it.
/// </summary>
public sealed class SpendInitializationCache
{
    private readonly ConcurrentDictionary<string, byte> _keys = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    /// <summary>Reconciles a key exactly once, serializing concurrent first requests.</summary>
    public async Task EnsureInitializedAsync(
        string key,
        ISpendStore spend,
        Func<CancellationToken, Task<decimal>> reconcile,
        CancellationToken cancellationToken)
    {
        if (_keys.ContainsKey(key))
        {
            return;
        }

        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_keys.ContainsKey(key))
            {
                return;
            }

            var value = await reconcile(cancellationToken);
            await spend.InitializeAsync(key, value, cancellationToken);
            _keys[key] = 1;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Forgets every key. Used by tests to simulate a process restart.</summary>
    public void Clear()
    {
        _keys.Clear();
        _gates.Clear();
    }
}

/// <summary>
/// Enforces monthly budgets with atomic reservations. A reservation is taken before the
/// provider call using a conservative cost estimate, then reconciled with the actual cost,
/// so concurrent requests cannot overshoot a hard limit by more than one estimate.
/// </summary>
public sealed class BudgetService
{
    private readonly IBudgetStore _budgets;
    private readonly ISpendStore _spend;
    private readonly ISpendReconciler _reconciler;
    private readonly IAlertDispatcher _alerts;
    private readonly IOptionsMonitor<BudgetOptions> _options;
    private readonly SpendInitializationCache _initialized;
    private readonly BudgetCatalogCache _catalog;
    private readonly TimeProvider _time;
    private readonly ILogger<BudgetService> _logger;

    public BudgetService(
        IBudgetStore budgets,
        ISpendStore spend,
        ISpendReconciler reconciler,
        IAlertDispatcher alerts,
        IOptionsMonitor<BudgetOptions> options,
        SpendInitializationCache initialized,
        BudgetCatalogCache catalog,
        TimeProvider time,
        ILogger<BudgetService> logger)
    {
        _budgets = budgets;
        _spend = spend;
        _reconciler = reconciler;
        _alerts = alerts;
        _options = options;
        _initialized = initialized;
        _catalog = catalog;
        _time = time;
        _logger = logger;
    }

    public bool Enabled => _options.CurrentValue.Enabled;

    /// <summary>Default output-token allowance used when the request does not set one.</summary>
    public int DefaultMaxOutputTokens => _options.CurrentValue.DefaultMaxOutputTokens;

    /// <summary>Reserves budget for a request that is about to reach a provider.</summary>
    public async Task<BudgetDecision> TryReserveAsync(
        GatewayPrincipal principal,
        string? app,
        decimal estimatedCostUsd,
        CancellationToken cancellationToken)
    {
        if (!Enabled)
        {
            return BudgetDecision.Allow();
        }

        var period = BudgetPeriod.For(_time.GetUtcNow());
        IReadOnlyList<BudgetDefinition> applicable;
        try
        {
            applicable = await _catalog.GetApplicableAsync(
                principal.TenantId,
                principal.TeamId,
                app ?? principal.DefaultApp,
                _budgets,
                cancellationToken);
        }
        catch (Exception ex)
        {
            return Unavailable(ex, period);
        }

        if (applicable.Count == 0)
        {
            return BudgetDecision.Allow();
        }

        var entries = new List<BudgetReservationEntry>();
        foreach (var budget in applicable)
        {
            var key = SpendKey(budget.Id, period);

            decimal spent;
            try
            {
                spent = await GetSpendAsync(budget, key, period, cancellationToken);
            }
            catch (Exception ex)
            {
                await ReleaseAsync(entries, period, cancellationToken);
                return Unavailable(ex, period);
            }

            if (budget.HardLimit && spent + estimatedCostUsd > budget.MonthlyUsd)
            {
                await ReleaseAsync(entries, period, cancellationToken);
                _logger.LogWarning(
                    "Budget {BudgetId} denied a request: spent {Spent} + estimate {Estimate} exceeds {Limit}.",
                    budget.Id,
                    spent,
                    estimatedCostUsd,
                    budget.MonthlyUsd);
                return BudgetDecision.Deny(new BudgetState(budget, period, spent));
            }

            if (estimatedCostUsd > 0m)
            {
                var limit = budget.HardLimit ? budget.MonthlyUsd : decimal.MaxValue;
                bool reserved;
                try
                {
                    reserved = await _spend.TryReserveAsync(key, estimatedCostUsd, limit, cancellationToken);
                }
                catch (Exception ex)
                {
                    await ReleaseAsync(entries, period, cancellationToken);
                    return Unavailable(ex, period);
                }

                if (!reserved)
                {
                    await ReleaseAsync(entries, period, cancellationToken);
                    return BudgetDecision.Deny(new BudgetState(budget, period, spent));
                }
            }

            entries.Add(new BudgetReservationEntry(budget, key, estimatedCostUsd, spent));
        }

        return BudgetDecision.Allow(new BudgetReservation(period, entries));
    }

    /// <summary>Replaces the reservation with the actual cost and raises threshold alerts.</summary>
    public async Task CommitAsync(
        BudgetReservation? reservation,
        decimal actualCostUsd,
        CancellationToken cancellationToken)
    {
        if (reservation is null)
        {
            return;
        }

        foreach (var entry in reservation.Entries)
        {
            try
            {
                await _spend.CommitAsync(entry.Key, entry.ReservedUsd, actualCostUsd, cancellationToken);
                var spent = await _spend.GetAsync(entry.Key, cancellationToken);
                await MaybeAlertAsync(entry.Budget, reservation.Period, spent, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not commit budget spend for {BudgetId}.", entry.Budget.Id);
            }
        }
    }

    /// <summary>Releases a reservation without charging anything.</summary>
    public Task ReleaseAsync(BudgetReservation? reservation, CancellationToken cancellationToken) =>
        CommitAsync(reservation, 0m, cancellationToken);

    public Task<IReadOnlyList<BudgetDefinition>> ListAsync(string tenantId, CancellationToken cancellationToken) =>
        _budgets.ListAsync(tenantId, cancellationToken);

    public Task<BudgetDefinition?> FindAsync(string id, CancellationToken cancellationToken) =>
        _budgets.FindAsync(id, cancellationToken);

    public async Task<BudgetDefinition> UpsertAsync(BudgetDefinition budget, CancellationToken cancellationToken)
    {
        var saved = await _budgets.UpsertAsync(budget, cancellationToken);
        _catalog.Invalidate();
        return saved;
    }

    public Task<IReadOnlyList<AlertRecord>> ListAlertsAsync(
        string tenantId,
        int limit,
        CancellationToken cancellationToken) =>
        _budgets.ListAlertsAsync(tenantId, limit, cancellationToken);

    /// <summary>Returns every budget for a tenant with its current-period spend.</summary>
    public async Task<IReadOnlyList<BudgetState>> GetStatesAsync(
        string tenantId,
        CancellationToken cancellationToken)
    {
        var budgets = await _budgets.ListAsync(tenantId, cancellationToken);
        var period = BudgetPeriod.For(_time.GetUtcNow());
        var states = new List<BudgetState>(budgets.Count);

        foreach (var budget in budgets)
        {
            decimal spent = 0m;
            try
            {
                spent = await GetSpendAsync(budget, SpendKey(budget.Id, period), period, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read spend for budget {BudgetId}.", budget.Id);
            }

            states.Add(new BudgetState(budget, period, spent));
        }

        return states;
    }

    private async Task<decimal> GetSpendAsync(
        BudgetDefinition budget,
        string key,
        string period,
        CancellationToken cancellationToken)
    {
        await _initialized.EnsureInitializedAsync(
            key,
            _spend,
            ct => _reconciler.GetSpentAsync(budget, period, ct),
            cancellationToken);

        return await _spend.GetAsync(key, cancellationToken);
    }

    private async Task MaybeAlertAsync(
        BudgetDefinition budget,
        string period,
        decimal spent,
        CancellationToken cancellationToken)
    {
        var percent = budget.MonthlyUsd <= 0m
            ? 100d
            : (double)(spent / budget.MonthlyUsd) * 100d;

        var thresholds = new SortedSet<int>();
        if (percent >= budget.SoftPercent)
        {
            thresholds.Add(budget.SoftPercent);
        }

        if (percent >= 100d)
        {
            thresholds.Add(100);
        }

        foreach (var threshold in thresholds)
        {
            var alert = new AlertRecord(
                Ulid.NewUlid(),
                budget.TenantId,
                budget.Id,
                "budget_threshold",
                threshold,
                period,
                $"Budget '{budget.Id}' ({budget.Scope}) reached {percent:0.#}% of {budget.MonthlyUsd:0.######} USD (spent {spent:0.######} USD).",
                _time.GetUtcNow(),
                Delivered: false,
                DeliveryError: null);

            bool recorded;
            try
            {
                recorded = await _budgets.TryRecordAlertAsync(alert, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not record alert for budget {BudgetId}.", budget.Id);
                continue;
            }

            if (!recorded)
            {
                continue;
            }

            var error = await _alerts.DispatchAsync(alert, cancellationToken);
            try
            {
                await _budgets.UpdateAlertDeliveryAsync(
                    alert.Id,
                    error is null,
                    error,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not update alert delivery state for {AlertId}.", alert.Id);
            }
        }
    }

    private async Task ReleaseAsync(
        IReadOnlyList<BudgetReservationEntry> entries,
        string period,
        CancellationToken cancellationToken)
    {
        foreach (var entry in entries)
        {
            try
            {
                await _spend.CommitAsync(entry.Key, entry.ReservedUsd, 0m, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not release budget reservation for {BudgetId}.", entry.Budget.Id);
            }
        }
    }

    private BudgetDecision Unavailable(Exception ex, string period)
    {
        _logger.LogWarning(ex, "Budget store unavailable for period {Period}.", period);
        return _options.CurrentValue.FailClosed
            ? BudgetDecision.Deny()
            : BudgetDecision.Allow();
    }

    private static string SpendKey(string budgetId, string period) =>
        $"{ProductInfo.SpendKeyPrefix}{budgetId}:{period}";
}
