using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TokenGate.Api.Auth;
using TokenGate.Api.Middleware;
using TokenGate.Api.Routing;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;
using TokenGate.Core.Pricing;
using TokenGate.Core.Routing;
using TokenGate.Persistence;
using TokenGate.Persistence.Entities;

namespace TokenGate.Api.Endpoints;

/// <summary>
/// Exports and imports the portable configuration: routing, effective-dated pricing and budgets.
/// Gateway keys are deliberately excluded because their secrets are shown once and their hashes
/// are installation-specific.
/// </summary>
public static class ConfigEndpoints
{
    public const string FormatName = "tokengate.config";
    public const int FormatVersion = 1;

    public static IEndpointRouteBuilder MapConfigEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/admin/v1/config");
        group.MapGet("/export", ExportAsync);
        group.MapPost("/import", ImportAsync);
        return app;
    }

    private static async Task<IResult> ExportAsync(
        TokenGateDbContext db,
        RoutingConfigStore store,
        CancellationToken cancellationToken)
    {
        var latest = await db.ConfigVersions
            .AsNoTracking()
            .OrderByDescending(x => x.Version)
            .FirstOrDefaultAsync(cancellationToken);

        var routing = latest is null ? store.Current : DeserializeRouting(latest.ConfigJson) ?? store.Current;
        var routingVersion = latest?.Version ?? store.Version;

        var pricing = await db.Prices
            .AsNoTracking()
            .OrderBy(x => x.Deployment)
            .ThenBy(x => x.EffectiveFrom)
            .Select(x => new ConfigPrice
            {
                Deployment = x.Deployment,
                InPer1MUsd = x.InPer1MUsd,
                OutPer1MUsd = x.OutPer1MUsd,
                CachedInPer1MUsd = x.CachedInPer1MUsd,
                EffectiveFrom = x.EffectiveFrom
            })
            .ToListAsync(cancellationToken);

        var budgets = await db.Budgets
            .AsNoTracking()
            .OrderBy(x => x.TenantId)
            .ThenBy(x => x.TeamId)
            .ThenBy(x => x.App)
            .Select(x => new ConfigBudget
            {
                TenantId = x.TenantId,
                TeamId = x.TeamId,
                App = x.App,
                MonthlyUsd = x.MonthlyUsd,
                SoftPercent = x.SoftPercent,
                HardLimit = x.HardLimit
            })
            .ToListAsync(cancellationToken);

        return Results.Ok(new ConfigBundle
        {
            Format = FormatName,
            FormatVersion = FormatVersion,
            ExportedAt = DateTimeOffset.UtcNow,
            GatewayVersion = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? "unknown",
            RoutingVersion = routingVersion,
            Routing = routing,
            Pricing = pricing,
            Budgets = budgets
        });
    }

    private static async Task<IResult> ImportAsync(
        ConfigBundle bundle,
        bool? dryRun,
        HttpContext context,
        TokenGateDbContext db,
        RoutingConfigStore store,
        IConfiguration configuration,
        IPricingCatalog catalog,
        CancellationToken cancellationToken)
    {
        bundle.Pricing ??= [];
        bundle.Budgets ??= [];
        var errors = ValidateBundle(bundle, configuration);
        if (errors.Count > 0)
        {
            return Results.BadRequest(new { error = "invalid_config_bundle", errors });
        }

        var routingJson = bundle.Routing is null
            ? null
            : JsonSerializer.Serialize(Normalize(bundle.Routing), JsonDefaults.Api);

        var latest = await db.ConfigVersions
            .AsNoTracking()
            .OrderByDescending(x => x.Version)
            .FirstOrDefaultAsync(cancellationToken);
        var routingChanged = routingJson is not null &&
            !string.Equals(routingJson, latest?.ConfigJson ?? NormalizeSerialized(store.Current), StringComparison.Ordinal);

        var existingPrices = await db.Prices.AsNoTracking().ToListAsync(cancellationToken);
        var newPrices = new List<PriceEntity>();
        foreach (var price in bundle.Pricing)
        {
            var effectiveFrom = price.EffectiveFrom ?? DateTimeOffset.UtcNow;
            var exists = existingPrices.Any(x =>
                string.Equals(x.Deployment, price.Deployment.Trim(), StringComparison.OrdinalIgnoreCase) &&
                x.InPer1MUsd == price.InPer1MUsd &&
                x.OutPer1MUsd == price.OutPer1MUsd &&
                x.CachedInPer1MUsd == price.CachedInPer1MUsd &&
                x.EffectiveFrom == effectiveFrom);
            if (!exists)
            {
                newPrices.Add(new PriceEntity
                {
                    Deployment = price.Deployment.Trim(),
                    InPer1MUsd = price.InPer1MUsd,
                    OutPer1MUsd = price.OutPer1MUsd,
                    CachedInPer1MUsd = price.CachedInPer1MUsd,
                    EffectiveFrom = effectiveFrom
                });
            }
        }

        var existingBudgets = await db.Budgets.AsNoTracking().ToListAsync(cancellationToken);
        var newBudgets = new List<BudgetEntity>();
        foreach (var budget in bundle.Budgets)
        {
            var exists = existingBudgets.Any(x =>
                string.Equals(x.TenantId, budget.TenantId, StringComparison.Ordinal) &&
                string.Equals(x.TeamId, budget.TeamId, StringComparison.Ordinal) &&
                string.Equals(x.App, budget.App, StringComparison.OrdinalIgnoreCase));
            if (!exists)
            {
                newBudgets.Add(new BudgetEntity
                {
                    Id = Ulid.NewUlid(),
                    TenantId = budget.TenantId.Trim(),
                    TeamId = budget.TeamId,
                    App = budget.App,
                    MonthlyUsd = budget.MonthlyUsd,
                    SoftPercent = budget.SoftPercent,
                    HardLimit = budget.HardLimit,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                });
            }
        }

        if (dryRun == true)
        {
            return Results.Ok(new
            {
                dryRun = true,
                routingChanged,
                pricing = new { inserted = newPrices.Count, skipped = bundle.Pricing.Count - newPrices.Count },
                budgets = new { inserted = newBudgets.Count, skipped = bundle.Budgets.Count - newBudgets.Count }
            });
        }

        var principal = GetPrincipal(context);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        long appliedVersion = latest?.Version ?? store.Version;
        RoutingOptions? appliedRouting = null;
        if (routingChanged && bundle.Routing is not null)
        {
            var maxPersisted = latest?.Version ?? 0L;
            appliedVersion = Math.Max(store.Version, maxPersisted) + 1;
            appliedRouting = Normalize(bundle.Routing);
            db.ConfigVersions.Add(new ConfigVersion
            {
                Version = appliedVersion,
                ConfigJson = JsonSerializer.Serialize(appliedRouting, JsonDefaults.Api),
                CreatedAt = DateTimeOffset.UtcNow,
                CreatedBy = principal.KeyId,
                Comment = "config import"
            });
        }

        db.Prices.AddRange(newPrices);
        db.Budgets.AddRange(newBudgets);
        AuditRecorder.Record(
            db,
            context,
            "config.import",
            "config",
            appliedVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            new
            {
                routingChanged,
                pricingInserted = newPrices.Count,
                budgetsInserted = newBudgets.Count
            });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        if (appliedRouting is not null)
        {
            store.Apply(appliedRouting, appliedVersion);
        }

        if (newPrices.Count > 0)
        {
            catalog.Invalidate();
        }

        return Results.Ok(new
        {
            dryRun = false,
            routingVersion = appliedVersion,
            routingChanged,
            pricing = new { inserted = newPrices.Count, skipped = bundle.Pricing.Count - newPrices.Count },
            budgets = new { inserted = newBudgets.Count, skipped = bundle.Budgets.Count - newBudgets.Count }
        });
    }

    private static List<string> ValidateBundle(ConfigBundle bundle, IConfiguration configuration)
    {
        var errors = new List<string>();
        if (!string.Equals(bundle.Format, FormatName, StringComparison.Ordinal))
        {
            errors.Add($"format must be '{FormatName}'.");
        }

        if (bundle.FormatVersion != FormatVersion)
        {
            errors.Add($"formatVersion {bundle.FormatVersion} is not supported; expected {FormatVersion}.");
        }

        if (bundle.Pricing.Count > 1000)
        {
            errors.Add("pricing contains more than 1000 entries.");
        }

        if (bundle.Budgets.Count > 1000)
        {
            errors.Add("budgets contains more than 1000 entries.");
        }

        if (bundle.Routing is not null)
        {
            var allowedHosts = configuration.GetSection("Providers:AllowedHosts").Get<string[]>() ?? [];
            errors.AddRange(RoutingConfigValidator.Validate(bundle.Routing, allowedHosts));
        }

        foreach (var price in bundle.Pricing)
        {
            if (string.IsNullOrWhiteSpace(price.Deployment))
            {
                errors.Add("pricing.deployment is required.");
            }

            if (price.InPer1MUsd < 0 || price.OutPer1MUsd < 0 || price.CachedInPer1MUsd < 0)
            {
                errors.Add($"pricing for '{price.Deployment}' must be non-negative.");
            }
        }

        var scopes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var budget in bundle.Budgets)
        {
            if (string.IsNullOrWhiteSpace(budget.TenantId))
            {
                errors.Add("budgets.tenantId is required.");
            }

            if (budget.MonthlyUsd <= 0)
            {
                errors.Add($"budget for '{budget.TenantId}' must have a positive monthlyUsd.");
            }

            if (budget.SoftPercent is < 1 or > 100)
            {
                errors.Add($"budget for '{budget.TenantId}' must have softPercent between 1 and 100.");
            }

            var scope = $"{budget.TenantId}|{budget.TeamId}|{budget.App}";
            if (!scopes.Add(scope.ToLowerInvariant()))
            {
                errors.Add($"budget scope '{scope}' appears more than once.");
            }
        }

        return errors;
    }

    private static RoutingOptions Normalize(RoutingOptions options)
    {
        options.NormalizeComparers();
        return options;
    }

    private static string NormalizeSerialized(RoutingOptions options) =>
        JsonSerializer.Serialize(Normalize(options), JsonDefaults.Api);

    private static RoutingOptions? DeserializeRouting(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<RoutingOptions>(json, JsonDefaults.Api);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static GatewayPrincipal GetPrincipal(HttpContext context) =>
        context.Items[GatewayAuthenticationMiddleware.PrincipalItemKey] as GatewayPrincipal
        ?? throw GatewayException.Unauthorized();
}

/// <summary>A portable configuration bundle. Import is additive and idempotent.</summary>
public sealed class ConfigBundle
{
    public string Format { get; set; } = ConfigEndpoints.FormatName;

    public int FormatVersion { get; set; } = ConfigEndpoints.FormatVersion;

    public DateTimeOffset? ExportedAt { get; set; }

    public string? GatewayVersion { get; set; }

    public long RoutingVersion { get; set; }

    public RoutingOptions? Routing { get; set; }

    public List<ConfigPrice> Pricing { get; set; } = [];

    public List<ConfigBudget> Budgets { get; set; } = [];
}

public sealed class ConfigPrice
{
    public string Deployment { get; set; } = string.Empty;

    public decimal InPer1MUsd { get; set; }

    public decimal OutPer1MUsd { get; set; }

    public decimal? CachedInPer1MUsd { get; set; }

    public DateTimeOffset? EffectiveFrom { get; set; }
}

public sealed class ConfigBudget
{
    public string TenantId { get; set; } = string.Empty;

    public string? TeamId { get; set; }

    public string? App { get; set; }

    public decimal MonthlyUsd { get; set; }

    public int SoftPercent { get; set; } = 80;

    public bool HardLimit { get; set; }
}
