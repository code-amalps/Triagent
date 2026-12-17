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

    /// <summary>Default cosine-similarity threshold for semantic reuse.</summary>
    public double SemanticThreshold { get; set; } = 0.95;

    /// <summary>Optional per-deployment threshold override, keyed by deployment name.</summary>
    public Dictionary<string, double> SemanticThresholds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Maximum conversation turns (non-system messages) eligible for semantic reuse.</summary>
    public int SemanticMaxTurns { get; set; } = 10;

    /// <summary>Time-to-live for semantic index entries.</summary>
    public int SemanticTtlHours { get; set; } = 24;

    /// <summary>Soft cap for the in-memory semantic index. Oldest entries are evicted first.</summary>
    public int SemanticMaxEntries { get; set; } = 10_000;

    /// <summary>Skip semantic reuse when the request defines tools; tool output is rarely interchangeable.</summary>
    public bool SemanticExcludeTools { get; set; } = true;

    /// <summary>Skip semantic reuse for structured response formats.</summary>
    public bool SemanticExcludeResponseFormat { get; set; } = true;

    /// <summary>Reject a candidate when the query and candidate contain different numeric/ID tokens.</summary>
    public bool SemanticNumericGuard { get; set; } = true;

    /// <summary>Finish reasons that are safe to store and replay.</summary>
    public List<string> CacheableFinishReasons { get; set; } = ["stop", "tool_calls"];

    /// <summary>Upper bound for a single cache round trip before the gateway fails open.</summary>
    public int OperationTimeoutMs { get; set; } = 250;

    /// <summary>Upper bound for embedding plus vector search before the semantic cache fails open.</summary>
    public int SemanticTimeoutMs { get; set; } = 1_000;

    /// <summary>Soft cap for the in-memory store. Oldest entries are evicted first.</summary>
    public int MemoryMaxEntries { get; set; } = 10_000;

    /// <summary>Returns the configured semantic threshold for a deployment.</summary>
    public double GetSemanticThreshold(string? deployment)
    {
        if (!string.IsNullOrWhiteSpace(deployment))
        {
            foreach (var pair in SemanticThresholds)
            {
                if (string.Equals(pair.Key, deployment, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }
        }

        return SemanticThreshold;
    }
}

/// <summary>Prompt-trimming policies applied before routing and cache lookup.</summary>
public sealed class TrimmingOptions
{
    /// <summary>Master switch. When false the request is forwarded unchanged.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Keep only the most recent non-system messages.</summary>
    public bool HistoryWindowEnabled { get; set; } = true;

    /// <summary>Number of non-system messages retained when the history window is enabled.</summary>
    public int HistoryWindowMessages { get; set; } = 12;

    /// <summary>Remove duplicate non-system messages with identical text.</summary>
    public bool DedupeContextEnabled { get; set; } = true;

    /// <summary>Move system prompts to the front and normalize their whitespace for stable keys.</summary>
    public bool StabilizeSystemPromptEnabled { get; set; } = true;

    /// <summary>Cap <c>max_tokens</c> per route.</summary>
    public bool MaxTokensCapEnabled { get; set; }

    /// <summary>Default cap used when a route has no override.</summary>
    public int DefaultMaxTokens { get; set; } = 1_024;

    /// <summary>Per-deployment cap, keyed by deployment name.</summary>
    public Dictionary<string, int> MaxTokensByRoute { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns the effective max-token cap for a deployment.</summary>
    public int GetMaxTokens(string? deployment)
    {
        if (!string.IsNullOrWhiteSpace(deployment))
        {
            foreach (var pair in MaxTokensByRoute)
            {
                if (string.Equals(pair.Key, deployment, StringComparison.OrdinalIgnoreCase) && pair.Value > 0)
                {
                    return pair.Value;
                }
            }
        }

        return DefaultMaxTokens > 0 ? DefaultMaxTokens : 1_024;
    }
}

/// <summary>Embedding provider configuration used by the semantic cache and offline tuner.</summary>
public sealed class EmbeddingOptions
{
    /// <summary>Provider name: <c>Mock</c>, <c>OpenAICompat</c> or <c>AzureOpenAI</c>.</summary>
    public string Provider { get; set; } = "Mock";

    /// <summary>Embedding model name sent to OpenAI-compatible providers.</summary>
    public string Model { get; set; } = "text-embedding-3-small";

    /// <summary>Azure deployment name. Falls back to <see cref="Model"/> when empty.</summary>
    public string? Deployment { get; set; }

    /// <summary>Vector dimension. The deterministic embedder uses this exact size; real providers must return this size.</summary>
    public int Dimensions { get; set; } = 512;

    /// <summary>Base URL for an OpenAI-compatible embedding endpoint.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Azure OpenAI resource endpoint, for example <c>https://name.openai.azure.com</c>.</summary>
    public string? Endpoint { get; set; }

    public string? ApiKey { get; set; }

    /// <summary>Azure OpenAI API version.</summary>
    public string ApiVersion { get; set; } = "2024-10-21";

    /// <summary>Bounded timeout for one embedding call.</summary>
    public int TimeoutMs { get; set; } = 2_000;
}

/// <summary>Database configuration.</summary>
public sealed class DatabaseOptions
{
    public string Provider { get; set; } = "Sqlite";

    public string ConnectionString { get; set; } = "Data Source=App_Data/tokengate.db";

    /// <summary>
    /// Apply migrations on startup. Set to <c>false</c> when a deployment runs the migration job
    /// (<c>--migrate</c>) before the API replicas start.
    /// </summary>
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

/// <summary>Per-key request rate limiting and request safety limits.</summary>
public sealed class RateLimitOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Steady-state requests per minute allowed for one gateway key.</summary>
    public int RequestsPerMinute { get; set; } = 600;

    /// <summary>Maximum burst a key may send before the steady rate applies.</summary>
    public int Burst { get; set; } = 120;
}

/// <summary>
/// Coordination for running more than one gateway replica against the same database.
/// </summary>
public sealed class ClusterOptions
{
    /// <summary>
    /// Poll the persisted routing versions and apply updates made by other replicas.
    /// Disable only for a single-instance deployment that never receives admin routing updates.
    /// </summary>
    public bool ConfigSyncEnabled { get; set; } = true;

    /// <summary>Seconds between routing-version polls. This bounds propagation delay across replicas.</summary>
    public int ConfigSyncSeconds { get; set; } = 5;
}

/// <summary>Hard request limits enforced by the API host.</summary>
public sealed class LimitOptions
{
    /// <summary>Maximum request body size in bytes. Applies to the OpenAI-compatible endpoints.</summary>
    public long MaxRequestBodyBytes { get; set; } = 1_000_000;

    /// <summary>End-to-end request timeout in seconds.</summary>
    public int RequestTimeoutSeconds { get; set; } = 120;

    /// <summary>Grace period for in-flight work and the metering drain on shutdown.</summary>
    public int ShutdownTimeoutSeconds { get; set; } = 30;
}
