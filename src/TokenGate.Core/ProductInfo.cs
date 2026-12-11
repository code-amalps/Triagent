namespace TokenGate.Core;

/// <summary>
/// Product-level constants kept in one place so the application can be renamed
/// without hunting through the codebase.
/// </summary>
public static class ProductInfo
{
    /// <summary>Display name of the product.</summary>
    public const string Name = "TokenGate";

    /// <summary>Prefix used by gateway API keys.</summary>
    public const string KeyPrefix = "tg_";

    /// <summary>Prefix used by every gateway-specific HTTP header.</summary>
    public const string HeaderPrefix = "x-tg-";

    /// <summary>Prefix used by every cache key. Tenant id follows immediately.</summary>
    public const string CacheKeyPrefix = "tg:cache:";

    /// <summary>Prefix used by budget spend counters.</summary>
    public const string SpendKeyPrefix = "tg:spend:";

    /// <summary>Prefix used by semantic-cache vector index keys.</summary>
    public const string SemanticKeyPrefix = "tg:semantic:";

    /// <summary>Virtual model aliases resolved by the router.</summary>
    public static readonly IReadOnlyList<string> VirtualAliases =
        ["tg-auto", "tg-cheap", "tg-premium"];
}

/// <summary>Gateway-specific HTTP header names.</summary>
public static class TokenGateHeaders
{
    public const string App = ProductInfo.HeaderPrefix + "app";
    public const string Feature = ProductInfo.HeaderPrefix + "feature";
    public const string User = ProductInfo.HeaderPrefix + "user";
    public const string Tags = ProductInfo.HeaderPrefix + "tags";
    public const string Cache = ProductInfo.HeaderPrefix + "cache";
    public const string RoutePolicy = ProductInfo.HeaderPrefix + "route-policy";
    public const string Experiment = ProductInfo.HeaderPrefix + "experiment";
    public const string RequestId = ProductInfo.HeaderPrefix + "request-id";
    public const string ModelUsed = ProductInfo.HeaderPrefix + "model-used";
    public const string RouteReason = ProductInfo.HeaderPrefix + "route-reason";
    public const string FallbackFrom = ProductInfo.HeaderPrefix + "fallback-from";
    public const string Variant = ProductInfo.HeaderPrefix + "variant";
    public const string CostUsd = ProductInfo.HeaderPrefix + "cost-usd";
    public const string TokensSaved = ProductInfo.HeaderPrefix + "tokens-saved";
    public const string LatencyMs = ProductInfo.HeaderPrefix + "latency-ms";
    public const string Similarity = ProductInfo.HeaderPrefix + "similarity";
}
