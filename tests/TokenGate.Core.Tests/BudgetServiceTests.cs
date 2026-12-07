using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TokenGate.Core.Auth;
using TokenGate.Core.Budgets;

namespace TokenGate.Core.Tests;

public sealed class BudgetServiceTests
{
    private static readonly GatewayPrincipal Principal =
        new("key-1", "tenant-1", "team-1", "app-1", IsAdmin: false, AllowLogging: true, "tg_live_");

    [Fact]
    public async Task A_hard_limit_denies_a_request_that_would_exceed_the_month()
    {
        var store = new FakeBudgetStore();
        store.Budgets.Add(Budget(monthly: 1m, hardLimit: true));
        var service = Create(store, (_, _) => 0.9m);

        var decision = await service.TryReserveAsync(Principal, "app-1", 0.2m, CancellationToken.None);

        decision.Allowed.Should().BeFalse();
        decision.Exceeded!.Budget.Id.Should().Be("budget-1");
        decision.Exceeded.SpentUsd.Should().Be(0.9m);
    }

    [Fact]
    public async Task A_soft_limit_allows_the_request_and_fires_one_alert()
    {
        var store = new FakeBudgetStore();
        store.Budgets.Add(Budget(monthly: 1m, softPercent: 80, hardLimit: false));
        var dispatcher = new FakeAlertDispatcher();
        var service = Create(store, (_, _) => 0.79m, dispatcher: dispatcher);

        var first = await service.TryReserveAsync(Principal, "app-1", 0.05m, CancellationToken.None);
        first.Allowed.Should().BeTrue();
        await service.CommitAsync(first.Reservation, 0.05m, CancellationToken.None);

        dispatcher.Alerts.Should().ContainSingle()
            .Which.ThresholdPercent.Should().Be(80);

        var second = await service.TryReserveAsync(Principal, "app-1", 0.05m, CancellationToken.None);
        second.Allowed.Should().BeTrue();
        await service.CommitAsync(second.Reservation, 0.05m, CancellationToken.None);

        dispatcher.Alerts.Should().ContainSingle("the soft threshold must only fire once per period");
    }

    [Fact]
    public async Task Crossing_one_hundred_percent_fires_the_hundred_percent_alert()
    {
        var store = new FakeBudgetStore();
        store.Budgets.Add(Budget(monthly: 1m, softPercent: 80, hardLimit: false));
        var dispatcher = new FakeAlertDispatcher();
        var service = Create(store, (_, _) => 0.79m, dispatcher: dispatcher);

        var decision = await service.TryReserveAsync(Principal, "app-1", 0.25m, CancellationToken.None);
        decision.Allowed.Should().BeTrue();
        await service.CommitAsync(decision.Reservation, 0.25m, CancellationToken.None);

        dispatcher.Alerts.Select(x => x.ThresholdPercent).Should().Contain(100);
    }

    [Fact]
    public async Task A_new_month_uses_a_fresh_counter()
    {
        var store = new FakeBudgetStore();
        store.Budgets.Add(Budget(monthly: 1m, hardLimit: true));
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 31, 23, 0, 0, TimeSpan.Zero));
        var service = Create(
            store,
            (_, period) => period == "2026-01" ? 0.9m : 0m,
            time: clock);

        var january = await service.TryReserveAsync(Principal, "app-1", 0.2m, CancellationToken.None);
        january.Allowed.Should().BeFalse();

        clock.Advance(TimeSpan.FromHours(2));
        var february = await service.TryReserveAsync(Principal, "app-1", 0.2m, CancellationToken.None);

        february.Allowed.Should().BeTrue();
        february.Reservation!.Period.Should().Be("2026-02");
    }

    [Fact]
    public async Task A_reconciled_counter_is_used_on_the_first_request_after_a_restart()
    {
        var store = new FakeBudgetStore();
        store.Budgets.Add(Budget(monthly: 1m, hardLimit: true));
        var reconciler = (BudgetDefinition _, string _) => 0.95m;
        var service = Create(store, reconciler);

        var decision = await service.TryReserveAsync(Principal, "app-1", 0.1m, CancellationToken.None);

        decision.Allowed.Should().BeFalse();
        decision.Exceeded!.SpentUsd.Should().Be(0.95m);
    }

    [Fact]
    public async Task Disabled_budgets_allow_every_request()
    {
        var store = new FakeBudgetStore();
        store.Budgets.Add(Budget(monthly: 1m, hardLimit: true));
        var service = Create(store, (_, _) => 10m, options: new BudgetOptions { Enabled = false });

        var decision = await service.TryReserveAsync(Principal, "app-1", 10m, CancellationToken.None);

        decision.Allowed.Should().BeTrue();
        decision.Reservation.Should().BeNull();
    }

    private static BudgetService Create(
        FakeBudgetStore store,
        Func<BudgetDefinition, string, decimal> reconcile,
        FakeAlertDispatcher? dispatcher = null,
        BudgetOptions? options = null,
        TimeProvider? time = null)
    {
        var clock = time ?? new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero));
        return new BudgetService(
            store,
            new InMemorySpendStore(),
            new FakeReconciler(reconcile),
            dispatcher ?? new FakeAlertDispatcher(),
            new TestOptionsMonitor<BudgetOptions>(options ?? new BudgetOptions()),
            new SpendInitializationCache(),
            new BudgetCatalogCache(clock),
            clock,
            NullLogger<BudgetService>.Instance);
    }

    private static BudgetDefinition Budget(decimal monthly, int softPercent = 80, bool hardLimit = false) =>
        new(
            "budget-1",
            "tenant-1",
            null,
            null,
            monthly,
            softPercent,
            hardLimit,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);

    private sealed class FakeBudgetStore : IBudgetStore
    {
        public List<BudgetDefinition> Budgets { get; } = [];

        public List<AlertRecord> Alerts { get; } = [];

        private readonly HashSet<(string, string, int)> _alertKeys = [];

        public Task<IReadOnlyList<BudgetDefinition>> GetApplicableAsync(
            string tenantId,
            string? teamId,
            string? app,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BudgetDefinition>>(
                Budgets.Where(x => x.AppliesTo(tenantId, teamId, app)).ToList());

        public Task<IReadOnlyList<BudgetDefinition>> ListAsync(
            string tenantId,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BudgetDefinition>>(
                Budgets.Where(x => x.TenantId == tenantId).ToList());

        public Task<BudgetDefinition?> FindAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(Budgets.FirstOrDefault(x => x.Id == id));

        public Task<BudgetDefinition> UpsertAsync(
            BudgetDefinition budget,
            CancellationToken cancellationToken)
        {
            Budgets.RemoveAll(x => x.Id == budget.Id);
            Budgets.Add(budget);
            return Task.FromResult(budget);
        }

        public Task<bool> TryRecordAlertAsync(AlertRecord alert, CancellationToken cancellationToken)
        {
            var key = (alert.BudgetId ?? string.Empty, alert.Period, alert.ThresholdPercent);
            if (!_alertKeys.Add(key))
            {
                return Task.FromResult(false);
            }

            Alerts.Add(alert);
            return Task.FromResult(true);
        }

        public Task UpdateAlertDeliveryAsync(
            string alertId,
            bool delivered,
            string? error,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<AlertRecord>> ListAlertsAsync(
            string tenantId,
            int limit,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AlertRecord>>(
                Alerts.Where(x => x.TenantId == tenantId).Take(limit).ToList());
    }

    private sealed class FakeReconciler : ISpendReconciler
    {
        private readonly Func<BudgetDefinition, string, decimal> _reconcile;

        public FakeReconciler(Func<BudgetDefinition, string, decimal> reconcile) => _reconcile = reconcile;

        public Task<decimal> GetSpentAsync(
            BudgetDefinition budget,
            string period,
            CancellationToken cancellationToken) =>
            Task.FromResult(_reconcile(budget, period));
    }

    private sealed class FakeAlertDispatcher : IAlertDispatcher
    {
        public List<AlertRecord> Alerts { get; } = [];

        public Task<string?> DispatchAsync(AlertRecord alert, CancellationToken cancellationToken)
        {
            Alerts.Add(alert);
            return Task.FromResult<string?>(null);
        }
    }
}

internal sealed class TestOptionsMonitor<T> : IOptionsMonitor<T>
{
    public TestOptionsMonitor(T value) => CurrentValue = value;

    public T CurrentValue { get; }

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
