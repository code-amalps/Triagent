using Microsoft.EntityFrameworkCore;
using TokenGate.Api.Auth;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Persistence;
using TokenGate.Persistence.Auth;
using TokenGate.Persistence.Entities;

namespace TokenGate.Api.Endpoints;

/// <summary>Tenant, team, audit and identity endpoints for the access console.</summary>
public static class AccessEndpoints
{
    public static IEndpointRouteBuilder MapAccessEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin/v1");

        admin.MapGet("/auth/whoami", WhoAmIAsync);
        admin.MapGet("/tenants", ListTenantsAsync);
        admin.MapPost("/tenants", CreateTenantAsync);
        admin.MapPatch("/tenants/{id}", RenameTenantAsync);
        admin.MapDelete("/tenants/{id}", DeleteTenantAsync);
        admin.MapGet("/teams", ListTeamsAsync);
        admin.MapPost("/teams", CreateTeamAsync);
        admin.MapPatch("/teams/{id}", RenameTeamAsync);
        admin.MapDelete("/teams/{id}", DeleteTeamAsync);
        admin.MapGet("/audit", ListAuditAsync);

        return app;
    }

    private static async Task<IResult> WhoAmIAsync(
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        DateTimeOffset? lastUsedAt = null;

        if (principal.KeyId.Length == 26)
        {
            lastUsedAt = DateTimeOffset.UtcNow;
            await db.ApiKeys
                .Where(x => x.Id == principal.KeyId)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(x => x.LastUsedAt, lastUsedAt),
                    cancellationToken);
        }

        return Results.Ok(new
        {
            keyId = principal.KeyId,
            keyPrefix = principal.KeyPrefix,
            role = principal.Role,
            tenantId = principal.TenantId,
            teamId = principal.TeamId,
            defaultApp = principal.DefaultApp,
            allowLogging = principal.AllowLogging,
            lastUsedAt
        });
    }

    private static async Task<IResult> ListTenantsAsync(
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        var query = db.Tenants.AsNoTracking();
        if (!principal.IsAdmin)
        {
            query = query.Where(x => x.Id == principal.TenantId);
        }

        var tenants = await query
            .OrderBy(x => x.Name)
            .Select(x => new
            {
                id = x.Id,
                name = x.Name,
                createdAt = x.CreatedAt,
                teams = db.Teams.Count(team => team.TenantId == x.Id),
                keys = db.ApiKeys.Count(key => key.TenantId == x.Id && key.RevokedAt == null)
            })
            .ToListAsync(cancellationToken);

        return Results.Ok(new { data = tenants });
    }

    private static async Task<IResult> CreateTenantAsync(
        TenantRequest request,
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var name = NormalizeName(request.Name);
        if (name is null)
        {
            return Results.BadRequest(new { error = "name_required" });
        }

        var now = DateTimeOffset.UtcNow;
        var tenant = new Tenant { Id = Ulid.NewUlid(now), Name = name, CreatedAt = now };
        Team? team = null;

        var teamName = NormalizeName(request.TeamName);
        if (teamName is not null)
        {
            team = new Team { Id = Ulid.NewUlid(now), TenantId = tenant.Id, Name = teamName };
        }

        db.Tenants.Add(tenant);
        if (team is not null)
        {
            db.Teams.Add(team);
        }

        AuditRecorder.Record(
            db,
            context,
            "tenant.create",
            "tenant",
            tenant.Id,
            new { name, teamName },
            tenant.Id);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Created($"/admin/v1/tenants/{tenant.Id}", new
        {
            id = tenant.Id,
            name = tenant.Name,
            createdAt = tenant.CreatedAt,
            team = team is null ? null : new { id = team.Id, tenantId = team.TenantId, name = team.Name }
        });
    }

    private static async Task<IResult> RenameTenantAsync(
        string id,
        TenantRequest request,
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        if (!principal.IsAdmin && id != principal.TenantId)
        {
            return Results.Forbid();
        }

        var tenant = await db.Tenants.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (tenant is null)
        {
            return Results.NotFound(new { error = "tenant_not_found" });
        }

        var name = NormalizeName(request.Name);
        if (name is null)
        {
            return Results.BadRequest(new { error = "name_required" });
        }

        tenant.Name = name;
        AuditRecorder.Record(
            db,
            context,
            "tenant.update",
            "tenant",
            tenant.Id,
            new { name },
            tenant.Id);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok(new
        {
            id = tenant.Id,
            name = tenant.Name,
            createdAt = tenant.CreatedAt
        });
    }

    private static async Task<IResult> DeleteTenantAsync(
        string id,
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var tenant = await db.Tenants.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (tenant is null)
        {
            return Results.NotFound(new { error = "tenant_not_found" });
        }

        var keys = await db.ApiKeys.CountAsync(x => x.TenantId == id, cancellationToken);
        var requests = await db.Requests.CountAsync(x => x.TenantId == id, cancellationToken);
        var budgets = await db.Budgets.CountAsync(x => x.TenantId == id, cancellationToken);
        if (keys + requests + budgets > 0)
        {
            return Results.Conflict(new
            {
                error = "tenant_in_use",
                keys,
                requests,
                budgets
            });
        }

        var name = tenant.Name;
        db.Tenants.Remove(tenant);
        AuditRecorder.Record(
            db,
            context,
            "tenant.delete",
            "tenant",
            id,
            new { name },
            id);
        await db.SaveChangesAsync(cancellationToken);

        return Results.NoContent();
    }

    private static async Task<IResult> ListTeamsAsync(
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        var tenant = EmptyToNull(context.Request.Query["tenant"]);

        var query = db.Teams.AsNoTracking();
        if (principal.IsAdmin)
        {
            if (tenant is not null)
            {
                query = query.Where(x => x.TenantId == tenant);
            }
        }
        else
        {
            query = query.Where(x => x.TenantId == principal.TenantId);
        }

        var teams = await query
            .OrderBy(x => x.Name)
            .Select(x => new
            {
                id = x.Id,
                tenantId = x.TenantId,
                name = x.Name,
                keys = db.ApiKeys.Count(key => key.TeamId == x.Id && key.RevokedAt == null)
            })
            .ToListAsync(cancellationToken);

        return Results.Ok(new { data = teams });
    }

    private static async Task<IResult> CreateTeamAsync(
        TeamRequest request,
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        var tenantId = string.IsNullOrWhiteSpace(request.TenantId) ? principal.TenantId : request.TenantId!;
        if (!principal.IsAdmin && tenantId != principal.TenantId)
        {
            return Results.Forbid();
        }

        var name = NormalizeName(request.Name);
        if (name is null)
        {
            return Results.BadRequest(new { error = "name_required" });
        }

        if (!await db.Tenants.AnyAsync(x => x.Id == tenantId, cancellationToken))
        {
            return Results.BadRequest(new { error = "tenant_not_found" });
        }

        if (await db.Teams.AnyAsync(x => x.TenantId == tenantId && x.Name == name, cancellationToken))
        {
            return Results.Conflict(new { error = "team_exists" });
        }

        var team = new Team { Id = Ulid.NewUlid(), TenantId = tenantId, Name = name };
        db.Teams.Add(team);
        AuditRecorder.Record(
            db,
            context,
            "team.create",
            "team",
            team.Id,
            new { name, tenantId },
            tenantId);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Created($"/admin/v1/teams/{team.Id}", new
        {
            id = team.Id,
            tenantId = team.TenantId,
            name = team.Name
        });
    }

    private static async Task<IResult> RenameTeamAsync(
        string id,
        TeamRequest request,
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        var team = await db.Teams.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (team is null)
        {
            return Results.NotFound(new { error = "team_not_found" });
        }

        if (!principal.IsAdmin && team.TenantId != principal.TenantId)
        {
            return Results.Forbid();
        }

        var name = NormalizeName(request.Name);
        if (name is null)
        {
            return Results.BadRequest(new { error = "name_required" });
        }

        if (await db.Teams.AnyAsync(
                x => x.TenantId == team.TenantId && x.Name == name && x.Id != id,
                cancellationToken))
        {
            return Results.Conflict(new { error = "team_exists" });
        }

        team.Name = name;
        AuditRecorder.Record(
            db,
            context,
            "team.update",
            "team",
            team.Id,
            new { name },
            team.TenantId);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Ok(new { id = team.Id, tenantId = team.TenantId, name = team.Name });
    }

    private static async Task<IResult> DeleteTeamAsync(
        string id,
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var team = await db.Teams.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (team is null)
        {
            return Results.NotFound(new { error = "team_not_found" });
        }

        var keys = await db.ApiKeys.CountAsync(x => x.TeamId == id, cancellationToken);
        var budgets = await db.Budgets.CountAsync(x => x.TeamId == id, cancellationToken);
        if (keys + budgets > 0)
        {
            return Results.Conflict(new { error = "team_in_use", keys, budgets });
        }

        var tenantId = team.TenantId;
        var name = team.Name;
        db.Teams.Remove(team);
        AuditRecorder.Record(
            db,
            context,
            "team.delete",
            "team",
            id,
            new { name },
            tenantId);
        await db.SaveChangesAsync(cancellationToken);

        return Results.NoContent();
    }

    private static async Task<IResult> ListAuditAsync(
        HttpContext context,
        TokenGateDbContext db,
        CancellationToken cancellationToken)
    {
        var principal = context.GetGatewayPrincipal();
        var limit = ParseInt(context.Request.Query["limit"], 100) ?? 100;
        var action = EmptyToNull(context.Request.Query["action"]);
        var actor = EmptyToNull(context.Request.Query["actor"]);
        var targetId = EmptyToNull(context.Request.Query["targetId"]);

        var query = db.AuditLog.AsNoTracking();
        if (!principal.IsAdmin)
        {
            query = query.Where(x => x.TenantId == principal.TenantId);
        }

        if (action is not null)
        {
            query = query.Where(x => x.Action.StartsWith(action));
        }

        if (actor is not null)
        {
            query = query.Where(x => x.ActorPrefix == actor || x.ActorKeyId == actor);
        }

        if (targetId is not null)
        {
            query = query.Where(x => x.TargetId == targetId);
        }

        var rows = await query
            .OrderByDescending(x => x.CreatedAt)
            .Take(Math.Clamp(limit, 1, 500))
            .Select(x => new
            {
                id = x.Id,
                tenantId = x.TenantId,
                actorKeyId = x.ActorKeyId,
                actorPrefix = x.ActorPrefix,
                actorRole = x.ActorRole,
                action = x.Action,
                targetType = x.TargetType,
                targetId = x.TargetId,
                detail = x.DetailJson,
                createdAt = x.CreatedAt
            })
            .ToListAsync(cancellationToken);

        return Results.Ok(new { data = rows });
    }

    private static string? NormalizeName(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 200 ? null : trimmed;
    }

    private static int? ParseInt(string? value, int? fallback) =>
        int.TryParse(value, out var parsed) ? parsed : fallback;

    private static string? EmptyToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    public sealed record TenantRequest(string? Name, string? TeamName);

    public sealed record TeamRequest(string? TenantId, string? Name);
}
