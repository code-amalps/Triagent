namespace TokenGate.Core.Configuration;

/// <summary>Root routing configuration: aliases, policies, experiments and deployments.</summary>
public sealed class RoutingOptions
{
    public Dictionary<string, AliasConfig> Aliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, PolicyConfig> Policies { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, ExperimentConfig> Experiments { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, DeploymentConfig> Deployments { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Default model used when a request names an unknown bare model.</summary>
    public string? DefaultDeployment { get; set; }

    /// <summary>Retry, timeout and circuit-breaker tuning for provider calls.</summary>
    public ResilienceOptions Resilience { get; set; } = new();

    /// <summary>
    /// Restores case-insensitive comparers after JSON binding, which replaces dictionary
    /// properties with default-comparer instances.
    /// </summary>
    public void NormalizeComparers()
    {
        Aliases = new Dictionary<string, AliasConfig>(Aliases, StringComparer.OrdinalIgnoreCase);
        Policies = new Dictionary<string, PolicyConfig>(Policies, StringComparer.OrdinalIgnoreCase);
        Experiments = new Dictionary<string, ExperimentConfig>(Experiments, StringComparer.OrdinalIgnoreCase);
        Deployments = new Dictionary<string, DeploymentConfig>(Deployments, StringComparer.OrdinalIgnoreCase);

        foreach (var experiment in Experiments.Values)
        {
            experiment.Variants = new Dictionary<string, int>(
                experiment.Variants,
                StringComparer.OrdinalIgnoreCase);
        }
    }
}

/// <summary>A virtual model alias, resolved to a fallback chain, a policy or an experiment.</summary>
public sealed class AliasConfig
{
    public List<string> Chain { get; set; } = [];

    public string? Policy { get; set; }

    public string? Experiment { get; set; }

    public bool Enabled { get; set; } = true;
}

/// <summary>A weighted A/B split with a sticky assignment key.</summary>
public sealed class ExperimentConfig
{
    /// <summary>Variant name mapped to its weight. Variant names resolve like routing targets.</summary>
    public Dictionary<string, int> Variants { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Header used for stickiness. Defaults to <c>x-tg-user</c>.</summary>
    public string? StickyHeader { get; set; }

    public bool Enabled { get; set; } = true;
}

/// <summary>Resilience tuning for provider calls (retry, circuit breaker).</summary>
public sealed class ResilienceOptions
{
    /// <summary>Number of retries for transient failures before moving down the chain.</summary>
    public int RetryCount { get; set; } = 1;

    public int RetryBaseDelayMs { get; set; } = 100;

    public int RetryMaxDelayMs { get; set; } = 1_000;

    /// <summary>Consecutive failures before a deployment's circuit opens.</summary>
    public int CircuitFailureThreshold { get; set; } = 5;

    /// <summary>Seconds a circuit stays open before a trial request is allowed.</summary>
    public int CircuitBreakSeconds { get; set; } = 30;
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
