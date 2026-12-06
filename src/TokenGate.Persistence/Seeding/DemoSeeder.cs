using Microsoft.EntityFrameworkCore;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Core.Configuration;
using TokenGate.Persistence.Entities;

namespace TokenGate.Persistence.Seeding;

/// <summary>Result of an idempotent demo seed.</summary>
public sealed record SeedResult(
    string TenantId,
    string TeamId,
    bool TenantKeyCreated,
    bool AdminKeyCreated,
    int PricesCreated);

/// <summary>Creates the demo tenant, team, bootstrap keys and deployment prices.</summary>
public static class DemoSeeder
{
    private const string DemoTeamName = "Demo Team";

    public static async Task<SeedResult> SeedAsync(
        TokenGateDbContext db,
        AuthOptions auth,
        RoutingOptions routing,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var tenantId = auth.DevTenantId;
        var tenantName = string.IsNullOrWhiteSpace(auth.DevTenantName) ? "Demo" : auth.DevTenantName;

        var tenant = await db.Tenants.FirstOrDefaultAsync(x => x.Id == tenantId, cancellationToken);
        if (tenant is null)
        {
            tenant = new Tenant { Id = tenantId, Name = tenantName, CreatedAt = now };
            db.Tenants.Add(tenant);
        }

        var team = await db.Teams.FirstOrDefaultAsync(
            x => x.TenantId == tenantId && x.Name == DemoTeamName,
            cancellationToken);
        if (team is null)
        {
            team = new Team { Id = Ulid.NewUlid(now), TenantId = tenantId, Name = DemoTeamName };
            db.Teams.Add(team);
        }

        var tenantKeyCreated = false;
        if (!string.IsNullOrWhiteSpace(auth.DevTenantKey))
        {
            tenantKeyCreated = await EnsureKeyAsync(
                db,
                auth.DevTenantKey,
                tenantId,
                team.Id,
                auth.DevTenantName,
                admin: false,
                now,
                cancellationToken);
        }

        var adminKeyCreated = false;
        if (!string.IsNullOrWhiteSpace(auth.DevAdminKey))
        {
            adminKeyCreated = await EnsureKeyAsync(
                db,
                auth.DevAdminKey,
                tenantId,
                team.Id,
                auth.DevTenantName,
                admin: true,
                now,
                cancellationToken);
        }

        var pricesCreated = 0;
        foreach (var deployment in routing.Deployments)
        {
            var price = deployment.Value.Price;
            if (price.InPer1M <= 0 && price.OutPer1M <= 0)
            {
                continue;
            }

            var exists = await db.Prices.AnyAsync(x => x.Deployment == deployment.Key, cancellationToken);
            if (exists)
            {
                continue;
            }

            db.Prices.Add(new PriceEntity
            {
                Deployment = deployment.Key,
                InPer1MUsd = price.InPer1M,
                OutPer1MUsd = price.OutPer1M,
                CachedInPer1MUsd = price.CachedInPer1M,
                EffectiveFrom = now
            });
            pricesCreated++;
        }

        await db.SaveChangesAsync(cancellationToken);
        return new SeedResult(tenantId, team.Id, tenantKeyCreated, adminKeyCreated, pricesCreated);
    }

    private static async Task<bool> EnsureKeyAsync(
        TokenGateDbContext db,
        string rawKey,
        string tenantId,
        string teamId,
        string? defaultApp,
        bool admin,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var hash = ApiKeyHasher.Hash(rawKey);
        var exists = await db.ApiKeys.AnyAsync(x => x.KeyHash == hash, cancellationToken);
        if (exists)
        {
            return false;
        }

        db.ApiKeys.Add(new ApiKeyEntity
        {
            Id = Ulid.NewUlid(now),
            TenantId = tenantId,
            TeamId = teamId,
            DefaultApp = defaultApp,
            KeyPrefix = ApiKeyHasher.Prefix(rawKey),
            KeyHash = hash,
            IsAdmin = admin,
            AllowLogging = true,
            CreatedAt = now
        });

        return true;
    }
}
