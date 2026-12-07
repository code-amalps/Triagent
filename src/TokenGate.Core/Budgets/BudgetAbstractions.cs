namespace TokenGate.Core.Budgets;

/// <summary>Persists budget definitions and alerts.</summary>
public interface IBudgetStore
{
    Task<IReadOnlyList<BudgetDefinition>> GetApplicableAsync(
        string tenantId,
        string? teamId,
        string? app,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<BudgetDefinition>> ListAsync(string tenantId, CancellationToken cancellationToken);

    Task<BudgetDefinition?> FindAsync(string id, CancellationToken cancellationToken);

    Task<BudgetDefinition> UpsertAsync(BudgetDefinition budget, CancellationToken cancellationToken);

    /// <summary>Inserts an alert. Returns false when the threshold already fired this period.</summary>
    Task<bool> TryRecordAlertAsync(AlertRecord alert, CancellationToken cancellationToken);

    Task UpdateAlertDeliveryAsync(
        string alertId,
        bool delivered,
        string? error,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AlertRecord>> ListAlertsAsync(
        string tenantId,
        int limit,
        CancellationToken cancellationToken);
}

/// <summary>Atomic spend counters. Money is decimal; implementations keep it exact.</summary>
public interface ISpendStore
{
    Task<decimal> GetAsync(string key, CancellationToken cancellationToken);

    /// <summary>Sets the counter only when it does not exist yet (used for reconciliation).</summary>
    Task InitializeAsync(string key, decimal value, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically adds <paramref name="amount"/> when the result stays within
    /// <paramref name="limit"/>. Returns false when the reservation would exceed the limit.
    /// </summary>
    Task<bool> TryReserveAsync(string key, decimal amount, decimal limit, CancellationToken cancellationToken);

    /// <summary>Replaces a reservation with the actual cost, which may be lower or higher.</summary>
    Task CommitAsync(string key, decimal reserved, decimal actual, CancellationToken cancellationToken);
}

/// <summary>Rebuilds a period's spend from persisted request records after a restart.</summary>
public interface ISpendReconciler
{
    Task<decimal> GetSpentAsync(BudgetDefinition budget, string period, CancellationToken cancellationToken);
}

/// <summary>One delivery target for alerts.</summary>
public interface IAlertSink
{
    string Name { get; }

    Task SendAsync(AlertRecord alert, CancellationToken cancellationToken);
}

/// <summary>Fans an alert out to every configured sink.</summary>
public interface IAlertDispatcher
{
    /// <summary>Returns null on full success, otherwise a description of the failures.</summary>
    Task<string?> DispatchAsync(AlertRecord alert, CancellationToken cancellationToken);
}
