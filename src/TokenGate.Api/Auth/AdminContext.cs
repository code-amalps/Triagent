using System.Text.Json;
using TokenGate.Api.Middleware;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Core.Models;
using TokenGate.Persistence;
using TokenGate.Persistence.Entities;

namespace TokenGate.Api.Auth;

/// <summary>Reads the authenticated principal placed by the gateway middleware.</summary>
public static class AdminContext
{
    public static GatewayPrincipal GetGatewayPrincipal(this HttpContext context) =>
        context.Items[GatewayAuthenticationMiddleware.PrincipalItemKey] as GatewayPrincipal
        ?? throw Core.Errors.GatewayException.Unauthorized();
}

/// <summary>Writes audit rows for administrative mutations.</summary>
public static class AuditRecorder
{
    public static AuditEntry Record(
        TokenGateDbContext db,
        HttpContext context,
        string action,
        string targetType,
        string? targetId = null,
        object? detail = null,
        string? tenantId = null)
    {
        var principal = context.GetGatewayPrincipal();
        return Record(
            db,
            tenantId ?? principal.TenantId,
            principal.KeyId,
            principal.KeyPrefix,
            principal.Role,
            action,
            targetType,
            targetId,
            detail);
    }

    public static AuditEntry RecordSystem(
        TokenGateDbContext db,
        string? tenantId,
        string action,
        string targetType,
        string? targetId = null,
        object? detail = null) =>
        Record(db, tenantId, "setup", "setup", "system", action, targetType, targetId, detail);

    private static AuditEntry Record(
        TokenGateDbContext db,
        string? tenantId,
        string actorKeyId,
        string actorPrefix,
        string actorRole,
        string action,
        string targetType,
        string? targetId,
        object? detail)
    {
        var entry = new AuditEntry
        {
            Id = Ulid.NewUlid(),
            TenantId = tenantId,
            ActorKeyId = actorKeyId,
            ActorPrefix = actorPrefix,
            ActorRole = actorRole,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            DetailJson = detail is null ? null : JsonSerializer.Serialize(detail, JsonDefaults.Api),
            CreatedAt = DateTimeOffset.UtcNow
        };

        db.AuditLog.Add(entry);
        return entry;
    }
}
