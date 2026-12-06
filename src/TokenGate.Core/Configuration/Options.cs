namespace TokenGate.Core.Configuration;

/// <summary>Root routing configuration: aliases, policies and deployments.</summary>
public sealed class RoutingOptions
{
    public Dictionary<string, AliasConfig> Aliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, PolicyConfig> Policies { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, DeploymentConfig> Deployments { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Default model used when a request names an unknown bare model.</summary>
    public string? DefaultDeployment { get; set; }
}

/// <summary>A virtual model alias, resolved to a fallback chain or a policy.</summary>
public sealed class AliasConfig
{
    public List<string> Chain { get; set; } = [];

    public string? Policy { get; set; }

    public bool Enabled { get; set; } = true;
}

/// <summary>A routing policy: ordered rules plus a default target.</summary>
public sealed class PolicyConfig
{
    public List<PolicyRule> Rules { get; set; } = [];

    public string Default { get; set; } = string.Empty;
}

/// <summary>A single routing rule.</summary>
public sealed class PolicyRule
{
    public RuleCondition When { get; set; } = new();

    public string Use { get; set; } = string.Empty;
}

/// <summary>Conditions for a routing rule. All configured conditions must match.</summary>
public sealed class RuleCondition
{
    public string? Tag { get; set; }

    public int? PromptTokensLt { get; set; }

    public bool? HasTools { get; set; }

    public string? Header { get; set; }

    public string? HeaderValue { get; set; }

    public string? App { get; set; }

    public string? Feature { get; set; }
}

/// <summary>A provider deployment with its price.</summary>
public sealed class DeploymentConfig
{
    public string Provider { get; set; } = "mock";

    public string? Deployment { get; set; }

    public string? Model { get; set; }

    public string? BaseUrl { get; set; }

    public string? ApiVersion { get; set; }

    public bool Enabled { get; set; } = true;

    public PriceConfig Price { get; set; } = new();

    public int TimeoutSeconds { get; set; } = 60;
}

/// <summary>USD price per one million tokens.</summary>
public sealed class PriceConfig
{
    public decimal InPer1M { get; set; }

    public decimal OutPer1M { get; set; }

    public decimal? CachedInPer1M { get; set; }
}

/// <summary>Cache-related configuration.</summary>
public sealed class CacheOptions
{
    public bool Enabled { get; set; } = true;

    public string Provider { get; set; } = "Memory";

    public double MaxTemperature { get; set; } = 0.2;

    public int TtlHours { get; set; } = 24;

    public bool SemanticEnabled { get; set; }

    public double SemanticThreshold { get; set; } = 0.95;

    /// <summary>Finish reasons that are safe to store and replay.</summary>
    public List<string> CacheableFinishReasons { get; set; } = ["stop", "tool_calls"];

    /// <summary>Upper bound for a single cache round trip before the gateway fails open.</summary>
    public int OperationTimeoutMs { get; set; } = 250;

    /// <summary>Soft cap for the in-memory store. Oldest entries are evicted first.</summary>
    public int MemoryMaxEntries { get; set; } = 10_000;
}

/// <summary>Database configuration.</summary>
public sealed class DatabaseOptions
{
    public string Provider { get; set; } = "Sqlite";

    public string ConnectionString { get; set; } = "Data Source=App_Data/tokengate.db";

    /// <summary>Apply migrations (SQLite) or create the schema (other providers) on startup.</summary>
    public bool AutoMigrate { get; set; } = true;

    /// <summary>Maximum number of request records written per database round trip.</summary>
    public int WriterBatchSize { get; set; } = 200;

    /// <summary>Bounded in-memory queue capacity for request records.</summary>
    public int WriterQueueCapacity { get; set; } = 10_000;
}

/// <summary>Redis configuration. When disabled or unavailable the gateway fails open.</summary>
public sealed class RedisOptions
{
    public bool Enabled { get; set; }

    public string ConnectionString { get; set; } = string.Empty;
}
