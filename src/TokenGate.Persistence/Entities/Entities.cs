namespace TokenGate.Persistence.Entities;

/// <summary>A billing tenant.</summary>
public sealed class Tenant
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A team inside a tenant.</summary>
public sealed class Team
{
    public string Id { get; set; } = string.Empty;

    public string TenantId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
}

/// <summary>A hashed gateway API key.</summary>
public sealed class ApiKeyEntity
{
    public string Id { get; set; } = string.Empty;

    public string TenantId { get; set; } = string.Empty;

    public string? TeamId { get; set; }

    public string? DefaultApp { get; set; }

    public string KeyPrefix { get; set; } = string.Empty;

    public string KeyHash { get; set; } = string.Empty;

    public bool IsAdmin { get; set; }

    public bool AllowLogging { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>A persisted routing configuration version.</summary>
public sealed class ConfigVersion
{
    public int Id { get; set; }

    public long Version { get; set; }

    public string ConfigJson { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public string? CreatedBy { get; set; }

    public string? Comment { get; set; }
}

/// <summary>An effective-dated price for a deployment.</summary>
public sealed class PriceEntity
{
    public int Id { get; set; }

    public string Deployment { get; set; } = string.Empty;

    public decimal InPer1MUsd { get; set; }

    public decimal OutPer1MUsd { get; set; }

    public decimal? CachedInPer1MUsd { get; set; }

    public DateTimeOffset EffectiveFrom { get; set; } = DateTimeOffset.UtcNow;
}
