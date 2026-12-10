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

    public bool IsViewer { get; set; }

    public bool AllowLogging { get; set; } = true;

    public DateTimeOffset? LastUsedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>An append-only record of an administrative mutation.</summary>
public sealed class AuditEntry
{
    public string Id { get; set; } = string.Empty;

    public string? TenantId { get; set; }

    public string ActorKeyId { get; set; } = string.Empty;

    public string ActorPrefix { get; set; } = string.Empty;

    public string ActorRole { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    public string TargetType { get; set; } = string.Empty;

    public string? TargetId { get; set; }

    public string? DetailJson { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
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

/// <summary>A monthly budget scoped to a tenant, team or app.</summary>
public sealed class BudgetEntity
{
    public string Id { get; set; } = string.Empty;

    public string TenantId { get; set; } = string.Empty;

    public string? TeamId { get; set; }

    public string? App { get; set; }

    public decimal MonthlyUsd { get; set; }

    public int SoftPercent { get; set; } = 80;

    public bool HardLimit { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A redacted prompt/response pair with a retention deadline.</summary>
public sealed class RequestPayloadEntity
{
    public string RequestId { get; set; } = string.Empty;

    public string TenantId { get; set; } = string.Empty;

    public string PromptRedacted { get; set; } = string.Empty;

    public string? ResponseRedacted { get; set; }

    public int RedactionCount { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A thumbs up/down attached to a gateway request.</summary>
public sealed class FeedbackEntity
{
    public long Id { get; set; }

    public string RequestId { get; set; } = string.Empty;

    public string Rating { get; set; } = string.Empty;

    public string? Comment { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>One judge result for a request. One row per request and rubric version.</summary>
public sealed class EvalResultEntity
{
    public long Id { get; set; }

    public string RequestId { get; set; } = string.Empty;

    public string TenantId { get; set; } = string.Empty;

    public string JudgeModel { get; set; } = string.Empty;

    public string RubricVersion { get; set; } = string.Empty;

    public int? Correctness { get; set; }

    public int? Helpfulness { get; set; }

    public int? Groundedness { get; set; }

    public string? Reasoning { get; set; }

    public string? JudgeError { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A manual or automatic evaluation batch, used by the runs list.</summary>
public sealed class EvalRunEntity
{
    public string Id { get; set; } = string.Empty;

    public string TenantId { get; set; } = string.Empty;

    public DateTimeOffset From { get; set; }

    public DateTimeOffset To { get; set; }

    public string? ExperimentId { get; set; }

    public string Status { get; set; } = EvalRunStatuses.Queued;

    public string JudgeModel { get; set; } = string.Empty;

    public string RubricVersion { get; set; } = string.Empty;

    public int Sampled { get; set; }

    public int Evaluated { get; set; }

    public int Errors { get; set; }

    public string? CreatedBy { get; set; }

    public string? Error { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>Lifecycle values for <see cref="EvalRunEntity.Status"/>.</summary>
public static class EvalRunStatuses
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Completed = "completed";
    public const string CompletedWithErrors = "completed_with_errors";
    public const string Failed = "failed";
}

/// <summary>A fired alert. Threshold alerts are unique per budget, period and threshold.</summary>
public sealed class AlertEntity
{
    public string Id { get; set; } = string.Empty;

    public string TenantId { get; set; } = string.Empty;

    public string? BudgetId { get; set; }

    public string Type { get; set; } = string.Empty;

    public int ThresholdPercent { get; set; }

    public string Period { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public bool Delivered { get; set; }

    public string? DeliveryError { get; set; }
}
