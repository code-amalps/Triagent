using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TokenGate.Api.Auth;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Persistence;
using TokenGate.Persistence.Auth;
using TokenGate.Persistence.Entities;

namespace TokenGate.Api.Endpoints;

/// <summary>First-run setup. Available only while no admin key exists anywhere.</summary>
public static class SetupEndpoints
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static IEndpointRouteBuilder MapSetupEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/admin/v1/setup/status", GetStatusAsync);
        app.MapPost("/admin/v1/setup", CompleteAsync);
        return app;
    }

    private static async Task<IResult> GetStatusAsync(
        TokenGateDbContext db,
        IOptions<AuthOptions> auth,
        CancellationToken cancellationToken)
    {
        var required = await IsRequiredAsync(db, auth.Value, cancellationToken);
        return Results.Ok(new
        {
            required,
            productName = ProductInfo.Name,
            devKeyAvailable = !string.IsNullOrWhiteSpace(auth.Value.DevAdminKey)
        });
    }

    private static async Task<IResult> CompleteAsync(
        SetupRequest request,
        HttpContext context,
        TokenGateDbContext db,
        IOptions<AuthOptions> auth,
        EfApiKeyStore keyStore,
        CancellationToken cancellationToken)
    {
        var tenantName = request.TenantName?.Trim();
        if (string.IsNullOrWhiteSpace(tenantName) || tenantName.Length > 200)
        {
            return Results.BadRequest(new { error = "tenant_name_required" });
        }

        Team? team = null;
        ApiKeyEntity key;
        Tenant tenant;

        await Gate.WaitAsync(cancellationToken);
        try
        {
            if (!await IsRequiredAsync(db, auth.Value, cancellationToken))
            {
                return Results.Conflict(new { error = "setup_already_completed" });
            }

            var now = DateTimeOffset.UtcNow;
            tenant = new Tenant { Id = Ulid.NewUlid(now), Name = tenantName, CreatedAt = now };

            var teamName = request.TeamName?.Trim();
            if (!string.IsNullOrWhiteSpace(teamName))
            {
                team = new Team
                {
                    Id = Ulid.NewUlid(now),
                    TenantId = tenant.Id,
                    Name = teamName.Length > 200 ? teamName[..200] : teamName
                };
            }

            var rawKey = ApiKeyHasher.CreateKey(admin: true);
            key = new ApiKeyEntity
            {
                Id = Ulid.NewUlid(now),
                TenantId = tenant.Id,
                TeamId = team?.Id,
                DefaultApp = "default",
                KeyPrefix = ApiKeyHasher.Prefix(rawKey),
                KeyHash = ApiKeyHasher.Hash(rawKey),
                IsAdmin = true,
                AllowLogging = true,
                CreatedAt = now
            };

            db.Tenants.Add(tenant);
            if (team is not null)
            {
                db.Teams.Add(team);
            }

            db.ApiKeys.Add(key);
            AuditRecorder.RecordSystem(
                db,
                tenant.Id,
                "setup.complete",
                "tenant",
                tenant.Id,
                new { tenantName, teamName });
            await db.SaveChangesAsync(cancellationToken);
            keyStore.InvalidateAll();

            var baseUrl = $"{context.Request.Scheme}://{context.Request.Host}";
            return Results.Created($"/admin/v1/tenants/{tenant.Id}", new
            {
                tenantId = tenant.Id,
                teamId = team?.Id,
                tenantName = tenant.Name,
                keyPrefix = key.KeyPrefix,
                key = rawKey,
                warning = "Store this admin key now. It is shown only once.",
                sample = new
                {
                    baseUrl = baseUrl + "/v1",
                    curl = $"curl {baseUrl}/v1/chat/completions -H \"Authorization: Bearer {rawKey}\" " +
                        "-H \"Content-Type: application/json\" " +
                        "-d '{\"model\":\"tg-auto\",\"messages\":[{\"role\":\"user\",\"content\":\"Hello\"}]}'",
                    python = "from openai import OpenAI\n" +
                        $"client = OpenAI(base_url=\"{baseUrl}/v1\", api_key=\"{rawKey}\")\n" +
                        "reply = client.chat.completions.create(model=\"tg-auto\", " +
                        "messages=[{\"role\": \"user\", \"content\": \"Hello\"}])\n" +
                        "print(reply.choices[0].message.content)"
                }
            });
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<bool> IsRequiredAsync(
        TokenGateDbContext db,
        AuthOptions auth,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(auth.DevAdminKey))
        {
            return false;
        }

        return !await db.ApiKeys.AnyAsync(
            x => x.IsAdmin && x.RevokedAt == null,
            cancellationToken);
    }

    public sealed record SetupRequest(string? TenantName, string? TeamName);
}
