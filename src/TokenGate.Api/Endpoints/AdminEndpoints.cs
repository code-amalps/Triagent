using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TokenGate.Api.Auth;
using TokenGate.Api.Middleware;
using TokenGate.Api.Routing;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Core.Budgets;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Metering;
using TokenGate.Core.Models;
using TokenGate.Core.Pricing;
using TokenGate.Core.Routing;
using TokenGate.Persistence;
using TokenGate.Persistence.Admin;
using TokenGate.Persistence.Auth;
using TokenGate.Persistence.Entities;
using TokenGate.Persistence.Seeding;
using TokenGate.Providers;

namespace TokenGate.Api.Endpoints;

/// <summary>Admin API for usage, request exploration, keys and pricing.</summary>
public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin/v1");

        admin.MapGet("/usage/summary", GetUsageSummaryAsync);
        admin.MapGet("/usage/timeseries", GetUsageTimeSeriesAsync);
        admin.MapGet("/usage/breakdown", GetUsageBreakdownAsync);
        admin.MapGet("/requests", GetRequestsAsync);
        admin.MapGet("/requests/{id}", GetRequestAsync);
        admin.MapGet("/keys", ListKeysAsync);
        admin.MapPost("/keys", CreateKeyAsync);
        admin.MapPatch("/keys/{id}", UpdateKeyAsync);
        admin.MapDelete("/keys/{id}", RevokeKeyAsync);
        admin.MapGet("/pricing", ListPricesAsync);
        admin.MapPost("/pricing", CreatePriceAsync);
        admin.MapGet("/budgets", ListBudgetsAsync);
        admin.MapPost("/budgets", CreateBudgetAsync);
        admin.MapPatch("/budgets/{id}", UpdateBudgetAsync);
        admin.MapGet("/alerts", ListAlertsAsync);
        admin.MapGet("/routing", GetRoutingAsync);
        admin.MapPut("/routing", UpdateRoutingAsync);
        admin.MapGet("/routing/versions", ListRoutingVersionsAsync);
        admin.MapGet("/routing/versions/{version:long}", GetRoutingVersionAsync);
        admin.MapGet("/cache/stats", GetCacheStatsAsync);
        admin.MapPost("/cache/purge", PurgeCacheAsync);
        admin.MapGet("/metering/stats", GetMeteringStats);
        admin.MapGet("/system/health", GetSystemHealthAsync);
        admin.MapGet("/runtime", GetRuntime);
        admin.MapPost("/seed", SeedAsync);

        return app;
    }

    private static async Task<IResult> GetUsageSummaryAsync(
        HttpContext context,
        AdminQueryService queries,
        CancellationToken cancellationToken)
    {
        var filter = ParseFilter(context);
        return Results.Ok(await queries.GetSummaryAsync(filter, cancellationToken));
    }

    private static async Task<IResult> GetUsageTimeSeriesAsync(
        HttpContext context,
        AdminQueryService queries,
        CancellationToken cancellationToken)
    {
        var filter = ParseFilter(context);
        var bucket = context.Request.Query["bucket"].ToString();
        if (string.IsNullOrWhiteSpace(bucket))
        {
            bucket = "hour";
        }

        return Results.Ok(await queries.GetTimeSeriesAsync(filter, bucket, cancellationToken));
    }

    private static async Task<IResult> GetUsageBreakdownAsync(
        HttpContext context,
        AdminQueryService queries,
        CancellationToken cancellationToken)
    {
        var filter = ParseFilter(context);
        var by = context.Request.Query["by"].ToString();
        if (string.IsNullOrWhiteSpace(by))
        {
            by = "app";
        }

        try
        {
            return Results.Ok(await queries.GetBreakdownAsync(filter, by, cancellationToken));
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static async Task<IResult> GetRequestsAsync(
        HttpContext context,
        AdminQueryService queries,
        CancellationToken cancellationToken)
    {
        var filter = ParseFilter(context);
        var cursor = context.Request.Query["cursor"].ToString();
        var limit = ParseInt(context.Request.Query["limit"], 50) ?? 50;
        var records = await queries.GetRequestsAsync(filter, cursor, limit, cancellationToken);

        return Results.Ok(new
        {
            data = records,
            nextCursor = records.Count == Math.Clamp(limit, 1, 200) ? records[^1].Id : null
        });
    }

    private static async Task<IResult> GetRequestAsync(
        string id,
        HttpContext context,
        AdminQueryService queries,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var record = await queries.GetRequestAsync(id, cancellationToken);
        if (record is null)
        {
            return Results.NotFound(new { error = "request_not_found" });
        }

        var principal = context.GetGatewayPrincipal();
        if (!principal.IsAdmin && record.TenantId != principal.TenantId)
        {
            return Results.NotFound(new { error = "request_not_found" });
        }

        var payload = await db.RequestPayloads
            .AsNoTracking()
            .Where(item => item.RequestId == id)
            .Select(item => new
            {
                item.PromptRedacted,
                item.ResponseRedacted,
                item.RedactionCount,
                item.ExpiresAt
            })
            .FirstOrDefaultAsync(cancellationToken);

        var feedback = await db.Feedback
            .AsNoTracking()
            .Where(item => item.RequestId == id)
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => new
            {
                item.Id,
                item.Rating,
                item.Comment,
                item.CreatedAt
            })
            .ToListAsync(cancellationToken);

        var evaluations = await db.EvalResults
            .AsNoTracking()
            .Where(item => item.RequestId == id)
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => new
            {
                item.Id,
                item.JudgeModel,
                item.RubricVersion,
                item.Correctness,
                item.Helpfulness,
                item.Groundedness,
                item.Reasoning,
                item.JudgeError,
                item.CreatedAt
            })
            .ToListAsync(cancellationToken);

        var node = JsonSerializer.SerializeToNode(record, JsonDefaults.Api)?.AsObject();
        if (node is null)
        {
            return Results.Ok(record);
        }

        node["payload"] = payload is null ? null : JsonSerializer.SerializeToNode(payload, JsonDefaults.Api);
        node["feedback"] = JsonSerializer.SerializeToNode(feedback, JsonDefaults.Api);
        node["evaluations"] = JsonSerializer.SerializeToNode(evaluations, JsonDefaults.Api);
        return Results.Json(node, JsonDefaults.Api);
    }

    private static async Task<IResult> ListKeysAsync(
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = GetPrincipal(context);
        var query = db.ApiKeys.AsNoTracking();
        if (!principal.IsAdmin)
        {
            query = query.Where(x => x.TenantId == principal.TenantId);
        }

        var keys = await query
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new
            {
                id = x.Id,
                tenantId = x.TenantId,
                teamId = x.TeamId,
                defaultApp = x.DefaultApp,
                keyPrefix = x.KeyPrefix,
                isAdmin = x.IsAdmin,
                isViewer = x.IsViewer,
                role = x.IsAdmin ? "admin" : x.IsViewer ? "viewer" : "gateway",
                allowLogging = x.AllowLogging,
                lastUsedAt = x.LastUsedAt,
                createdAt = x.CreatedAt,
                revokedAt = x.RevokedAt
            })
            .ToListAsync(cancellationToken);

        return Results.Ok(new { data = keys });
    }

    private static async Task<IResult> CreateKeyAsync(
        HttpContext context,
        CreateKeyRequest request,
        TokenGateDbContext db,
        EfApiKeyStore keyStore,
        CancellationToken cancellationToken)
    {
        var principal = GetPrincipal(context);
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? principal.TenantId : request.TenantId!;
        var role = (request.Role ?? (request.IsAdmin == true ? "admin" : "gateway")).Trim().ToLowerInvariant();
        if (role is not ("admin" or "viewer" or "gateway"))
        {
            return Results.BadRequest(new { error = "invalid_role", allowed = new[] { "admin", "viewer", "gateway" } });
        }

        var isAdmin = role == "admin";
        var isViewer = role == "viewer";

        if (!principal.IsAdmin && (tenantId != principal.TenantId || isAdmin || isViewer))
        {
            return Results.Forbid();
        }

        var tenantExists = await db.Tenants.AnyAsync(x => x.Id == tenantId, cancellationToken);
        if (!tenantExists)
        {
            return Results.BadRequest(new { error = "tenant_not_found" });
        }

        if (!string.IsNullOrWhiteSpace(request.TeamId))
        {
            var teamExists = await db.Teams.AnyAsync(
                x => x.Id == request.TeamId && x.TenantId == tenantId,
                cancellationToken);
            if (!teamExists)
            {
                return Results.BadRequest(new { error = "team_not_found" });
            }
        }

        var rawKey = ApiKeyHasher.CreateKey(isAdmin);
        var now = DateTimeOffset.UtcNow;
        var entity = new ApiKeyEntity
        {
            Id = Ulid.NewUlid(now),
            TenantId = tenantId,
            TeamId = request.TeamId,
            DefaultApp = request.DefaultApp,
            KeyPrefix = ApiKeyHasher.Prefix(rawKey),
            KeyHash = ApiKeyHasher.Hash(rawKey),
            IsAdmin = isAdmin,
            IsViewer = isViewer,
            AllowLogging = request.AllowLogging ?? true,
            CreatedAt = now
        };

        db.ApiKeys.Add(entity);
        AuditRecorder.Record(
            db,
            context,
            "key.create",
            "key",
            entity.Id,
            new { entity.TenantId, entity.TeamId, role, entity.DefaultApp, entity.AllowLogging },
            entity.TenantId);
        await db.SaveChangesAsync(cancellationToken);
        keyStore.InvalidateAll();

        return Results.Created($"/admin/v1/keys/{entity.Id}", new
        {
            id = entity.Id,
            tenantId = entity.TenantId,
            teamId = entity.TeamId,
            defaultApp = entity.DefaultApp,
            keyPrefix = entity.KeyPrefix,
            isAdmin = entity.IsAdmin,
            isViewer = entity.IsViewer,
            role,
            allowLogging = entity.AllowLogging,
            lastUsedAt = entity.LastUsedAt,
            createdAt = entity.CreatedAt,
            key = rawKey,
            warning = "Store this key now. It is shown only once."
        });
    }

    private static async Task<IResult> UpdateKeyAsync(
        string id,
        UpdateKeyRequest request,
        HttpContext context,
        TokenGateDbContext db,
        EfApiKeyStore keyStore,
        CancellationToken cancellationToken)
    {
        var principal = GetPrincipal(context);
        var entity = await db.ApiKeys.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (entity is null)
        {
            return Results.NotFound(new { error = "key_not_found" });
        }

        if (!principal.IsAdmin && entity.TenantId != principal.TenantId)
        {
            return Results.Forbid();
        }

        if (request.DefaultApp is not null)
        {
            entity.DefaultApp = request.DefaultApp;
        }

        if (request.AllowLogging is not null)
        {
            entity.AllowLogging = request.AllowLogging.Value;
        }

        if (request.Revoked is not null)
        {
            if (request.Revoked.Value && entity.Id == principal.KeyId)
            {
                return Results.Conflict(new { error = "cannot_revoke_current_key" });
            }

            entity.RevokedAt = request.Revoked.Value ? DateTimeOffset.UtcNow : null;
        }

        AuditRecorder.Record(
            db,
            context,
            request.Revoked == true ? "key.revoke" : "key.update",
            "key",
            entity.Id,
            new
            {
                entity.DefaultApp,
                entity.AllowLogging,
                revoked = entity.RevokedAt is not null
            },
            entity.TenantId);
        await db.SaveChangesAsync(cancellationToken);
        keyStore.InvalidateAll();

        return Results.Ok(new
        {
            id = entity.Id,
            tenantId = entity.TenantId,
            teamId = entity.TeamId,
            defaultApp = entity.DefaultApp,
            keyPrefix = entity.KeyPrefix,
            isAdmin = entity.IsAdmin,
            isViewer = entity.IsViewer,
            role = entity.IsAdmin ? "admin" : entity.IsViewer ? "viewer" : "gateway",
            allowLogging = entity.AllowLogging,
            lastUsedAt = entity.LastUsedAt,
            createdAt = entity.CreatedAt,
            revokedAt = entity.RevokedAt
        });
    }

    private static async Task<IResult> RevokeKeyAsync(
        string id,
        HttpContext context,
        TokenGateDbContext db,
        EfApiKeyStore keyStore,
        CancellationToken cancellationToken)
    {
        var principal = GetPrincipal(context);
        var entity = await db.ApiKeys.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (entity is null)
        {
            return Results.NotFound(new { error = "key_not_found" });
        }

        if (!principal.IsAdmin && entity.TenantId != principal.TenantId)
        {
            return Results.Forbid();
        }

        if (entity.Id == principal.KeyId)
        {
            return Results.Conflict(new { error = "cannot_revoke_current_key" });
        }

        entity.RevokedAt = DateTimeOffset.UtcNow;
        AuditRecorder.Record(
            db,
            context,
            "key.revoke",
            "key",
            entity.Id,
            new { entity.KeyPrefix },
            entity.TenantId);
        await db.SaveChangesAsync(cancellationToken);
        keyStore.InvalidateAll();
        return Results.NoContent();
    }

    private static async Task<IResult> ListPricesAsync(
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var deployment = context.Request.Query["deployment"].ToString();
        var query = db.Prices.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(deployment))
        {
            query = query.Where(x => x.Deployment == deployment);
        }

        var rows = await query
            .OrderBy(x => x.Deployment)
            .ThenByDescending(x => x.EffectiveFrom)
            .Select(x => new
            {
                id = x.Id,
                deployment = x.Deployment,
                inPer1MUsd = x.InPer1MUsd,
                outPer1MUsd = x.OutPer1MUsd,
                cachedInPer1MUsd = x.CachedInPer1MUsd,
                effectiveFrom = x.EffectiveFrom
            })
            .ToListAsync(cancellationToken);

        return Results.Ok(new { data = rows });
    }

    private static async Task<IResult> CreatePriceAsync(
        CreatePriceRequest request,
        HttpContext context,
        TokenGateDbContext db,
        IPricingCatalog catalog,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Deployment))
        {
            return Results.BadRequest(new { error = "deployment_required" });
        }

        if (request.InPer1MUsd < 0 || request.OutPer1MUsd < 0 || request.CachedInPer1MUsd < 0)
        {
            return Results.BadRequest(new { error = "price_must_be_non_negative" });
        }

        var entity = new PriceEntity
        {
            Deployment = request.Deployment.Trim(),
            InPer1MUsd = request.InPer1MUsd,
            OutPer1MUsd = request.OutPer1MUsd,
            CachedInPer1MUsd = request.CachedInPer1MUsd,
            EffectiveFrom = request.EffectiveFrom ?? DateTimeOffset.UtcNow
        };

        db.Prices.Add(entity);
        AuditRecorder.Record(
            db,
            context,
            "pricing.create",
            "price",
            entity.Id.ToString(CultureInfo.InvariantCulture),
            new
            {
                entity.Deployment,
                entity.InPer1MUsd,
                entity.OutPer1MUsd,
                entity.CachedInPer1MUsd,
                entity.EffectiveFrom
            });
        await db.SaveChangesAsync(cancellationToken);
        catalog.Invalidate();

        return Results.Created($"/admin/v1/pricing/{entity.Id}", new
        {
            id = entity.Id,
            deployment = entity.Deployment,
            inPer1MUsd = entity.InPer1MUsd,
            outPer1MUsd = entity.OutPer1MUsd,
            cachedInPer1MUsd = entity.CachedInPer1MUsd,
            effectiveFrom = entity.EffectiveFrom
        });
    }

    private static async Task<IResult> ListBudgetsAsync(
        HttpContext context,
        BudgetService budgets,
        CancellationToken cancellationToken)
    {
        var principal = GetPrincipal(context);
        var tenant = EmptyToNull(context.Request.Query["tenant"]) ?? principal.TenantId;
        var states = await budgets.GetStatesAsync(tenant, cancellationToken);
        return Results.Ok(new { data = states.Select(ToBudgetDto) });
    }

    private static async Task<IResult> CreateBudgetAsync(
        HttpContext context,
        BudgetRequest body,
        BudgetService budgets,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = GetPrincipal(context);
        var tenant = body.TenantId ?? principal.TenantId;
        var softPercent = body.SoftPercent ?? 80;

        var errors = ValidateBudget(body.MonthlyUsd, softPercent);
        if (errors.Count > 0)
        {
            return Results.BadRequest(new { error = "invalid_budget", errors });
        }

        var now = DateTimeOffset.UtcNow;
        var created = await budgets.UpsertAsync(
            new BudgetDefinition(
                string.Empty,
                tenant,
                body.TeamId,
                body.App,
                body.MonthlyUsd,
                softPercent,
                body.HardLimit ?? false,
                now,
                now),
            cancellationToken);

        AuditRecorder.Record(
            db,
            context,
            "budget.create",
            "budget",
            created.Id,
            new
            {
                created.TenantId,
                created.TeamId,
                created.App,
                created.MonthlyUsd,
                created.SoftPercent,
                created.HardLimit
            },
            created.TenantId);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Created($"/admin/v1/budgets/{created.Id}", created);
    }

    private static async Task<IResult> UpdateBudgetAsync(
        string id,
        BudgetPatch body,
        HttpContext context,
        BudgetService budgets,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var existing = await budgets.FindAsync(id, cancellationToken);
        if (existing is null)
        {
            return Results.NotFound(new { error = "budget_not_found" });
        }

        var monthlyUsd = body.MonthlyUsd ?? existing.MonthlyUsd;
        var softPercent = body.SoftPercent ?? existing.SoftPercent;
        var errors = ValidateBudget(monthlyUsd, softPercent);
        if (errors.Count > 0)
        {
            return Results.BadRequest(new { error = "invalid_budget", errors });
        }

        var updated = await budgets.UpsertAsync(
            existing with
            {
                TeamId = body.TeamId ?? existing.TeamId,
                App = body.App ?? existing.App,
                MonthlyUsd = monthlyUsd,
                SoftPercent = softPercent,
                HardLimit = body.HardLimit ?? existing.HardLimit,
                UpdatedAt = DateTimeOffset.UtcNow
            },
            cancellationToken);

        AuditRecorder.Record(
            db,
            context,
            "budget.update",
            "budget",
            updated.Id,
            new
            {
                updated.TeamId,
                updated.App,
                updated.MonthlyUsd,
                updated.SoftPercent,
                updated.HardLimit
            },
            updated.TenantId);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok(updated);
    }

    private static async Task<IResult> ListAlertsAsync(
        HttpContext context,
        BudgetService budgets,
        CancellationToken cancellationToken)
    {
        var principal = GetPrincipal(context);
        var tenant = EmptyToNull(context.Request.Query["tenant"]) ?? principal.TenantId;
        var limit = ParseInt(context.Request.Query["limit"], 100) ?? 100;
        var alerts = await budgets.ListAlertsAsync(tenant, limit, cancellationToken);
        return Results.Ok(new { data = alerts });
    }

    private static object ToBudgetDto(BudgetState state) => new
    {
        id = state.Budget.Id,
        tenantId = state.Budget.TenantId,
        teamId = state.Budget.TeamId,
        app = state.Budget.App,
        monthlyUsd = state.Budget.MonthlyUsd,
        softPercent = state.Budget.SoftPercent,
        hardLimit = state.Budget.HardLimit,
        period = state.Period,
        spentUsd = state.SpentUsd,
        remainingUsd = state.RemainingUsd,
        usedPercent = Math.Round(state.UsedPercent, 2)
    };

    private static List<string> ValidateBudget(decimal monthlyUsd, int softPercent)
    {
        var errors = new List<string>();
        if (monthlyUsd < 0m)
        {
            errors.Add("monthlyUsd must not be negative.");
        }

        if (softPercent is < 1 or > 100)
        {
            errors.Add("softPercent must be between 1 and 100.");
        }

        return errors;
    }

    private static IResult GetRoutingAsync(RoutingConfigStore store) =>
        Results.Ok(new
        {
            version = store.Version,
            config = store.Current
        });

    private static async Task<IResult> UpdateRoutingAsync(
        HttpContext context,
        RoutingOptions config,
        RoutingConfigStore store,
        IConfiguration configuration,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        config.NormalizeComparers();
        var allowedHosts = configuration.GetSection("Providers:AllowedHosts").Get<string[]>() ?? [];
        var errors = RoutingConfigValidator.Validate(config, allowedHosts);
        if (errors.Count > 0)
        {
            return Results.BadRequest(new { error = "invalid_routing_config", errors });
        }

        var principal = GetPrincipal(context);
        var maxPersisted = await db.ConfigVersions.MaxAsync(x => (long?)x.Version, cancellationToken) ?? 0L;
        var version = Math.Max(store.Version, maxPersisted) + 1;

        var entity = new ConfigVersion
        {
            Version = version,
            ConfigJson = JsonSerializer.Serialize(config, JsonDefaults.Api),
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = principal.KeyId,
            Comment = EmptyToNull(context.Request.Query["comment"])
        };

        db.ConfigVersions.Add(entity);
        AuditRecorder.Record(
            db,
            context,
            "routing.update",
            "routing",
            version.ToString(CultureInfo.InvariantCulture),
            new { version, entity.Comment });
        await db.SaveChangesAsync(cancellationToken);

        var applied = store.Apply(config, version);
        return Results.Ok(new
        {
            version = applied,
            config = store.Current
        });
    }

    private static async Task<IResult> ListRoutingVersionsAsync(
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var rows = await db.ConfigVersions
            .AsNoTracking()
            .OrderByDescending(x => x.Version)
            .Take(50)
            .Select(x => new
            {
                id = x.Id,
                version = x.Version,
                createdAt = x.CreatedAt,
                createdBy = x.CreatedBy,
                comment = x.Comment
            })
            .ToListAsync(cancellationToken);

        return Results.Ok(new { data = rows });
    }

    private static async Task<IResult> GetRoutingVersionAsync(
        long version,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var row = await db.ConfigVersions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Version == version, cancellationToken);

        if (row is null)
        {
            return Results.NotFound(new { error = "version_not_found" });
        }

        return Results.Ok(new
        {
            version = row.Version,
            createdAt = row.CreatedAt,
            createdBy = row.CreatedBy,
            comment = row.Comment,
            config = JsonSerializer.Deserialize<RoutingOptions>(row.ConfigJson, JsonDefaults.Api)
        });
    }

    private static IResult GetMeteringStats(IRequestRecordWriter writer) =>
        Results.Ok(writer.GetStats());

    private static async Task<IResult> GetSystemHealthAsync(
        TokenGateDbContext db,
        IRequestRecordWriter writer,
        IChatCache cache,
        ISemanticCache semanticCache,
        RoutingConfigStore routing,
        IOptions<ClusterOptions> cluster,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var database = "ready";
        var databaseLatencyMs = -1L;
        try
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            if (!await db.Database.CanConnectAsync(cancellationToken))
            {
                database = "unavailable";
            }

            databaseLatencyMs = stopwatch.ElapsedMilliseconds;
        }
        catch (Exception)
        {
            database = "unavailable";
        }

        CacheStatsSnapshot? cacheStats = null;
        try
        {
            cacheStats = await cache.GetStatsAsync(cancellationToken);
        }
        catch (Exception)
        {
            // Health must render even when a cache provider is down.
        }

        SemanticCacheStats? semanticStats = null;
        try
        {
            semanticStats = await semanticCache.GetStatsAsync(cancellationToken);
        }
        catch (Exception)
        {
        }

        var metering = writer.GetStats();
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "0.1.0";

        return Results.Ok(new
        {
            status = database == "ready" ? "ready" : "degraded",
            service = ProductInfo.Name,
            version,
            environment = environment.EnvironmentName,
            replica = Environment.GetEnvironmentVariable("HOSTNAME") ?? Environment.MachineName,
            startedAt = ProcessStartTime(),
            uptimeSeconds = (long)(DateTimeOffset.UtcNow - ProcessStartTime()).TotalSeconds,
            checks = new
            {
                database = new { status = database, latencyMs = databaseLatencyMs },
                cache = new
                {
                    provider = cache.ProviderName,
                    enabled = cache.Enabled,
                    hits = cacheStats?.Hits,
                    misses = cacheStats?.Misses,
                    hitRatio = cacheStats?.HitRatio,
                    errors = cacheStats?.Errors
                },
                semanticCache = new
                {
                    provider = semanticCache.ProviderName,
                    embedder = semanticCache.EmbedderName,
                    entries = semanticStats?.Entries
                },
                metering = new
                {
                    metering.Enqueued,
                    metering.Written,
                    metering.Dropped,
                    metering.Failed
                }
            },
            routing = new
            {
                version = routing.Version,
                aliases = routing.Current.Aliases.Count,
                deployments = routing.Current.Deployments.Count,
                configSyncEnabled = cluster.Value.ConfigSyncEnabled,
                configSyncSeconds = cluster.Value.ConfigSyncSeconds
            }
        });
    }

    private static DateTimeOffset ProcessStartTime()
    {
        try
        {
            return new DateTimeOffset(System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime(),
                TimeSpan.Zero);
        }
        catch (Exception)
        {
            return DateTimeOffset.UtcNow;
        }
    }

    private static IResult GetRuntime(
        IOptions<CacheOptions> cache,
        IOptions<BudgetOptions> budgets,
        IOptions<RoutingOptions> routing,
        IOptions<OpenAiCompatibleOptions> openAi,
        IOptions<AzureOpenAiOptions> azure,
        IOptions<PayloadLoggingOptions> payloadLogging,
        IOptions<EvaluationOptions> evaluation,
        IOptions<TrimmingOptions> trimming,
        ISemanticCache semanticCache)
    {
        var cacheOptions = cache.Value;
        var budgetOptions = budgets.Value;
        var routingOptions = routing.Value;

        return Results.Ok(new
        {
            cache = new
            {
                provider = cacheOptions.Provider,
                enabled = cacheOptions.Enabled,
                maxTemperature = cacheOptions.MaxTemperature,
                ttlHours = cacheOptions.TtlHours,
                semanticEnabled = cacheOptions.SemanticEnabled,
                semanticEmbedder = semanticCache.EmbedderName,
                semanticIndex = semanticCache.ProviderName,
                semanticThreshold = cacheOptions.SemanticThreshold,
                semanticMaxTurns = cacheOptions.SemanticMaxTurns,
                semanticThresholds = cacheOptions.SemanticThresholds
            },
            trimming = new
            {
                enabled = trimming.Value.Enabled,
                historyWindowEnabled = trimming.Value.HistoryWindowEnabled,
                historyWindowMessages = trimming.Value.HistoryWindowMessages,
                dedupeContextEnabled = trimming.Value.DedupeContextEnabled,
                stabilizeSystemPromptEnabled = trimming.Value.StabilizeSystemPromptEnabled,
                maxTokensCapEnabled = trimming.Value.MaxTokensCapEnabled,
                defaultMaxTokens = trimming.Value.DefaultMaxTokens,
                maxTokensByRoute = trimming.Value.MaxTokensByRoute
            },
            budgets = new
            {
                enabled = budgetOptions.Enabled,
                store = budgetOptions.Store,
                defaultSoftPercent = budgetOptions.DefaultSoftPercent,
                failClosed = budgetOptions.FailClosed
            },
            routing = new
            {
                deployments = routingOptions.Deployments.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                aliases = routingOptions.Aliases.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                policies = routingOptions.Policies.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                retryCount = routingOptions.Resilience.RetryCount,
                circuitFailureThreshold = routingOptions.Resilience.CircuitFailureThreshold,
                circuitBreakSeconds = routingOptions.Resilience.CircuitBreakSeconds
            },
            providers = new
            {
                mock = true,
                openAiCompat = !string.IsNullOrWhiteSpace(openAi.Value.ApiKey),
                azureOpenAi = !string.IsNullOrWhiteSpace(azure.Value.ApiKey)
            },
            payloadLogging = new
            {
                enabled = payloadLogging.Value.Enabled,
                sampleRate = payloadLogging.Value.SampleRate,
                retentionDays = payloadLogging.Value.RetentionDays,
                maxPromptChars = payloadLogging.Value.MaxPromptChars,
                maxResponseChars = payloadLogging.Value.MaxResponseChars
            },
            evaluation = new
            {
                enabled = evaluation.Value.Enabled,
                sampleRate = evaluation.Value.SampleRate,
                workerIntervalSeconds = evaluation.Value.WorkerIntervalSeconds,
                batchSize = evaluation.Value.BatchSize,
                judgeDeployment = evaluation.Value.JudgeDeployment,
                rubricVersion = TokenGate.Evaluation.Evaluation.JudgeRubric.Version
            }
        });
    }

    private static async Task<IResult> GetCacheStatsAsync(
        IChatCache cache,
        ISemanticCache semanticCache,
        TrimmingMetrics trimming,
        CancellationToken cancellationToken)
    {
        var exact = await cache.GetStatsAsync(cancellationToken);
        var semantic = await semanticCache.GetStatsAsync(cancellationToken);
        var trim = trimming.Snapshot();

        return Results.Ok(new
        {
            provider = exact.Provider,
            enabled = exact.Enabled,
            hits = exact.Hits,
            misses = exact.Misses,
            bypasses = exact.Bypasses,
            stores = exact.Stores,
            errors = exact.Errors,
            hitRatio = exact.HitRatio,
            entries = exact.Entries,
            approximateBytes = exact.ApproximateBytes,
            tokensSaved = exact.TokensSaved,
            costAvoidedUsd = exact.CostAvoidedUsd,
            semantic = new
            {
                provider = semantic.Provider,
                embedder = semantic.Embedder,
                enabled = semantic.Enabled,
                hits = semantic.Hits,
                misses = semantic.Misses,
                bypasses = semantic.Bypasses,
                stores = semantic.Stores,
                errors = semantic.Errors,
                hitRatio = semantic.HitRatio,
                averageSimilarity = semantic.AverageSimilarity,
                entries = semantic.Entries,
                approximateBytes = semantic.ApproximateBytes
            },
            trimming = new
            {
                calls = trim.Calls,
                changed = trim.Changed,
                messagesRemoved = trim.MessagesRemoved,
                promptTokensRemoved = trim.PromptTokensRemoved,
                historyTrims = trim.HistoryTrims,
                deduped = trim.Deduped,
                stabilized = trim.Stabilized,
                maxTokensCapped = trim.MaxTokensCapped
            }
        });
    }

    private static async Task<IResult> PurgeCacheAsync(
        HttpContext context,
        TokenGateDbContext db,
        IChatCache cache,
        ISemanticCache semanticCache,
        CancellationToken cancellationToken)
    {
        var tenant = EmptyToNull(context.Request.Query["tenant"]);
        var removed = await cache.PurgeAsync(tenant, cancellationToken);
        var semanticRemoved = await semanticCache.PurgeAsync(tenant, cancellationToken);
        AuditRecorder.Record(
            db,
            context,
            "cache.purge",
            "cache",
            tenant,
            new { tenant, purged = removed, semanticPurged = semanticRemoved });
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(new { purged = removed, semanticPurged = semanticRemoved, tenant });
    }

    private static async Task<IResult> SeedAsync(
        HttpContext context,
        TokenGateDbContext db,
        IOptions<AuthOptions> auth,
        IOptions<RoutingOptions> routing,
        IPricingCatalog catalog,
        EfApiKeyStore keyStore,
        CancellationToken cancellationToken)
    {
        var result = await DemoSeeder.SeedAsync(db, auth.Value, routing.Value, cancellationToken);
        AuditRecorder.Record(
            db,
            context,
            "seed.run",
            "seed",
            result.TenantId,
            result,
            result.TenantId);
        await db.SaveChangesAsync(cancellationToken);
        catalog.Invalidate();
        keyStore.InvalidateAll();
        return Results.Ok(result);
    }

    private static GatewayPrincipal GetPrincipal(HttpContext context) =>
        context.Items[GatewayAuthenticationMiddleware.PrincipalItemKey] as GatewayPrincipal
        ?? throw Core.Errors.GatewayException.Unauthorized();

    internal static UsageFilter ParseFilter(HttpContext context)
    {
        var now = DateTimeOffset.UtcNow;
        var from = ParseDate(context.Request.Query["from"]) ?? now.AddDays(-1);
        var to = ParseDate(context.Request.Query["to"]) ?? now;

        if (from > to)
        {
            (from, to) = (to, from);
        }

        return new UsageFilter(
            from,
            to,
            EmptyToNull(context.Request.Query["tenant"]),
            EmptyToNull(context.Request.Query["app"]),
            EmptyToNull(context.Request.Query["feature"]),
            EmptyToNull(context.Request.Query["model"]),
            ParseInt(context.Request.Query["status"], null),
            EmptyToNull(context.Request.Query["cacheStatus"]),
            ParseBool(context.Request.Query["streamed"]));
    }

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;

    private static int? ParseInt(string? value, int? fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;

    private static bool? ParseBool(string? value) =>
        bool.TryParse(value, out var parsed) ? parsed : null;

    private static string? EmptyToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    public sealed record CreateKeyRequest(
        string? TenantId,
        string? TeamId,
        string? DefaultApp,
        bool? IsAdmin,
        bool? AllowLogging,
        string? Role);

    public sealed record UpdateKeyRequest(
        string? DefaultApp,
        bool? AllowLogging,
        bool? Revoked);

    public sealed record CreatePriceRequest(
        string Deployment,
        decimal InPer1MUsd,
        decimal OutPer1MUsd,
        decimal? CachedInPer1MUsd,
        DateTimeOffset? EffectiveFrom);

    public sealed record BudgetRequest(
        string? TenantId,
        string? TeamId,
        string? App,
        decimal MonthlyUsd,
        int? SoftPercent,
        bool? HardLimit);

    public sealed record BudgetPatch(
        string? TeamId,
        string? App,
        decimal? MonthlyUsd,
        int? SoftPercent,
        bool? HardLimit);
}
