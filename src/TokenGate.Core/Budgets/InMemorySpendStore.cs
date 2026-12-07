namespace TokenGate.Core.Budgets;

/// <summary>
/// Process-local atomic spend counters. Used by default in development and tests; the
/// counter is reconciled from persisted requests on first use, so a restart rebuilds it.
/// </summary>
public sealed class InMemorySpendStore : ISpendStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, decimal> _values = new(StringComparer.Ordinal);

    public Task<decimal> GetAsync(string key, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_values.TryGetValue(key, out var value) ? value : 0m);
        }
    }

    public Task InitializeAsync(string key, decimal value, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_values.ContainsKey(key))
            {
                _values[key] = value;
            }
        }

        return Task.CompletedTask;
    }

    public Task<bool> TryReserveAsync(
        string key,
        decimal amount,
        decimal limit,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var current = _values.TryGetValue(key, out var value) ? value : 0m;
            if (current + amount > limit)
            {
                return Task.FromResult(false);
            }

            _values[key] = current + amount;
            return Task.FromResult(true);
        }
    }

    public Task CommitAsync(
        string key,
        decimal reserved,
        decimal actual,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var current = _values.TryGetValue(key, out var value) ? value : 0m;
            _values[key] = Math.Max(0m, current - reserved + actual);
        }

        return Task.CompletedTask;
    }

    /// <summary>Drops all counters. Used by tests to simulate a process restart.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _values.Clear();
        }
    }
}
