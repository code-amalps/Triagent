using FluentAssertions;
using TokenGate.Core.Budgets;

namespace TokenGate.Core.Tests;

public sealed class InMemorySpendStoreTests
{
    [Fact]
    public async Task Concurrent_reservations_never_exceed_the_limit()
    {
        var store = new InMemorySpendStore();
        const int requests = 200;
        const decimal amount = 0.01m;
        const decimal limit = 1m;

        var results = await Task.WhenAll(Enumerable.Range(0, requests).Select(_ =>
            store.TryReserveAsync("budget:period", amount, limit, CancellationToken.None)));

        results.Count(x => x).Should().Be(100);
        (await store.GetAsync("budget:period", CancellationToken.None)).Should().Be(1m);
    }

    [Fact]
    public async Task Committing_an_actual_cost_replaces_the_reservation()
    {
        var store = new InMemorySpendStore();

        (await store.TryReserveAsync("key", 0.5m, 1m, CancellationToken.None)).Should().BeTrue();
        await store.CommitAsync("key", 0.5m, 0.2m, CancellationToken.None);

        (await store.GetAsync("key", CancellationToken.None)).Should().Be(0.2m);
    }

    [Fact]
    public async Task Initialize_only_sets_a_missing_counter()
    {
        var store = new InMemorySpendStore();
        await store.TryReserveAsync("key", 0.3m, 1m, CancellationToken.None);

        await store.InitializeAsync("key", 0.9m, CancellationToken.None);

        (await store.GetAsync("key", CancellationToken.None)).Should().Be(0.3m);
    }
}
