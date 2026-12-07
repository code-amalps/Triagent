using System.Collections.Concurrent;

namespace TokenGate.Core.Budgets;

/// <summary>
/// Caches the budgets that apply to a tenant/team/app for a short window so the hot chat
/// path does not hit the database on every request. Admin writes invalidate the cache.
/// </summary>
public sealed class BudgetCatalogCache
{
    private static readonly TimeSpan TimeToLive = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;

    public BudgetCatalogCache(TimeProvider time) => _time = time;

    public async Task<IReadOnlyList<BudgetDefinition>> GetApplicableAsync(
        string tenantId,
        string? teamId,
        string? app,
        IBudgetStore store,
        CancellationToken cancellationToken)
    {
        var key = $"{tenantId}|{teamId}|{app}";
        if (_entries.TryGetValue(key, out var cached) &&
            _time.GetUtcNow() - cached.LoadedAt < TimeToLive)
        {
            return cached.Budgets;
        }

        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_entries.TryGetValue(key, out cached) &&
                _time.GetUtcNow() - cached.LoadedAt < TimeToLive)
            {
                return cached.Budgets;
            }

            var budgets = await store.GetApplicableAsync(tenantId, teamId, app, cancellationToken);
            _entries[key] = new Entry(_time.GetUtcNow(), budgets);
            return budgets;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Drops every cached lookup after a budget is created or changed.</summary>
    public void Invalidate() => _entries.Clear();

    private sealed record Entry(DateTimeOffset LoadedAt, IReadOnlyList<BudgetDefinition> Budgets);
}
