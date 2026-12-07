using System.Globalization;

namespace TokenGate.Core.Budgets;

/// <summary>Budget and alert configuration.</summary>
public sealed class BudgetOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Spend counter backend: <c>Memory</c> or <c>Redis</c>.</summary>
    public string Store { get; set; } = "Memory";

    /// <summary>Default soft threshold when a budget does not set one.</summary>
    public int DefaultSoftPercent { get; set; } = 80;

    /// <summary>
    /// When the spend store is unavailable, reject requests instead of failing open. Soft
    /// limits always fail open; this only affects hard limits.
    /// </summary>
    public bool FailClosed { get; set; }

    /// <summary>Optional webhook that receives fired alerts as JSON.</summary>
    public string? WebhookUrl { get; set; }

    public int WebhookTimeoutMs { get; set; } = 2_000;

    /// <summary>Redis connect/operation timeout for the spend counter.</summary>
    public int OperationTimeoutMs { get; set; } = 500;

    /// <summary>Output-token allowance used to reserve budget before a call.</summary>
    public int DefaultMaxOutputTokens { get; set; } = 512;
}

/// <summary>A monthly budget scoped to a tenant, optionally narrowed to a team and app.</summary>
public sealed record BudgetDefinition(
    string Id,
    string TenantId,
    string? TeamId,
    string? App,
    decimal MonthlyUsd,
    int SoftPercent,
    bool HardLimit,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public string Scope => App is not null ? $"app:{App}" : TeamId is not null ? $"team:{TeamId}" : "tenant";

    public bool AppliesTo(string tenantId, string? teamId, string? app) =>
        string.Equals(TenantId, tenantId, StringComparison.Ordinal) &&
        (TeamId is null || string.Equals(TeamId, teamId, StringComparison.Ordinal)) &&
        (App is null || string.Equals(App, app, StringComparison.Ordinal));
}

/// <summary>Current spend against one budget for a billing period.</summary>
public sealed record BudgetState(BudgetDefinition Budget, string Period, decimal SpentUsd)
{
    public decimal RemainingUsd => Math.Max(0m, Budget.MonthlyUsd - SpentUsd);

    public double UsedPercent => Budget.MonthlyUsd <= 0m
        ? 100d
        : (double)(SpentUsd / Budget.MonthlyUsd) * 100d;
}

/// <summary>One budget held by a reservation.</summary>
public sealed record BudgetReservationEntry(
    BudgetDefinition Budget,
    string Key,
    decimal ReservedUsd,
    decimal SpentBeforeUsd);

/// <summary>Budgets reserved for one in-flight request.</summary>
public sealed record BudgetReservation(string Period, IReadOnlyList<BudgetReservationEntry> Entries);

/// <summary>The outcome of a budget gate check.</summary>
public sealed record BudgetDecision(bool Allowed, BudgetReservation? Reservation, BudgetState? Exceeded)
{
    public static BudgetDecision Allow(BudgetReservation? reservation = null) => new(true, reservation, null);

    public static BudgetDecision Deny(BudgetState? state = null) => new(false, null, state);
}

/// <summary>A fired alert, persisted for the admin alerts view.</summary>
public sealed record AlertRecord(
    string Id,
    string TenantId,
    string? BudgetId,
    string Type,
    int ThresholdPercent,
    string Period,
    string Message,
    DateTimeOffset CreatedAt,
    bool Delivered,
    string? DeliveryError);

/// <summary>UTC month helpers for budget periods.</summary>
public static class BudgetPeriod
{
    /// <summary>Returns the period label, for example <c>2026-12</c>.</summary>
    public static string For(DateTimeOffset now) =>
        now.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>Returns the inclusive start and exclusive end of a period.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Range(string period)
    {
        if (!DateTime.TryParseExact(
                period,
                "yyyy-MM",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
        {
            throw new ArgumentException($"'{period}' is not a yyyy-MM budget period.", nameof(period));
        }

        var start = new DateTimeOffset(parsed.Year, parsed.Month, 1, 0, 0, 0, TimeSpan.Zero);
        return (start, start.AddMonths(1));
    }
}
