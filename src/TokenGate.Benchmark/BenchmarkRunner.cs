using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TokenGate.Cache;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;
using TokenGate.Core.Pricing;
using TokenGate.Core.Routing;
using TokenGate.Core.Tokens;

namespace TokenGate.Benchmark;

/// <summary>One benchmark condition from the P9 plan.</summary>
public sealed record BenchmarkCondition(
    string Id,
    string Name,
    bool ExactCache,
    bool SemanticCache,
    bool Routing,
    bool Trimming);

/// <summary>The eight conditions that make each lever's isolated effect visible.</summary>
public static class BenchmarkConditions
{
    public const string PremiumModel = "mock-large";
    public const string AutoModel = "tg-auto";

    public static readonly IReadOnlyList<BenchmarkCondition> All =
    [
        new("C0", "passthrough", false, false, false, false),
        new("C1", "exact cache", true, false, false, false),
        new("C2", "semantic cache", true, true, false, false),
        new("C3", "routing", false, false, true, false),
        new("C4", "trimming", false, false, false, true),
        new("C5", "all on", true, true, true, true)
    ];

    public static BenchmarkCondition Get(string id) =>
        All.FirstOrDefault(condition => string.Equals(condition.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentOutOfRangeException(nameof(id), id, "Unknown benchmark condition.");
}

/// <summary>One processed request: what was billed and whether the answer was correct.</summary>
public sealed record BenchRequestResult(
    string Workload,
    int Index,
    string ExpectedAnswer,
    string ServedAnswer,
    bool AnswerMatch,
    string Deployment,
    string RouteReason,
    string CacheStatus,
    int PromptTokens,
    int CompletionTokens,
    int BilledTokens,
    decimal CostUsd,
    int OriginalPromptTokens,
    int TrimmedPromptTokens,
    bool ExactHit,
    bool SemanticHit,
    double? Similarity,
    long ElapsedMicroseconds);

/// <summary>All requests for one workload/condition/seed combination.</summary>
public sealed record BenchSeedRun(
    string Workload,
    string ConditionId,
    int Seed,
    IReadOnlyList<BenchRequestResult> Requests);

/// <summary>
/// Replays the gateway pipeline in-process: resolve → trim → reroute → exact lookup → semantic
/// lookup → simulated provider → store. The simulated provider is deterministic, so cost, cache
/// and answer-reuse behaviour are measured without spending money. Provider latency is excluded;
/// the measured time is the harness pipeline time.
/// </summary>
public sealed class BenchmarkRunner
{
    public const string TenantId = "01JDEV0000000000000000000";

    private readonly RoutingOptions _routing;
    private readonly CacheOptions _cacheOptions;
    private readonly TrimmingOptions _trimmingOptions;
    private readonly IPricingService _pricing = new DeploymentPricingService();
    private readonly RoutingEngine _routingEngine = new();

    public RoutingOptions Routing => _routing;

    public CacheOptions CacheOptions => _cacheOptions;

    public BenchmarkRunner(string appSettingsPath)
    {
        if (!File.Exists(appSettingsPath))
        {
            throw new FileNotFoundException("The benchmark needs src/TokenGate.Api/appsettings.json.", appSettingsPath);
        }

        using var document = JsonDocument.Parse(File.ReadAllText(appSettingsPath));
        var root = document.RootElement;
        _routing = Read<RoutingOptions>(root, "Routing");
        _routing.NormalizeComparers();
        _cacheOptions = Read<CacheOptions>(root, "Cache");
        _trimmingOptions = Read<TrimmingOptions>(root, "Trimming");

        if (!_routing.Deployments.ContainsKey(BenchmarkConditions.PremiumModel))
        {
            throw new InvalidOperationException(
                $"The benchmark expects a '{BenchmarkConditions.PremiumModel}' deployment in appsettings.json.");
        }
    }

    public BenchSeedRun Run(
        string workload,
        IReadOnlyList<BenchRequest> requests,
        BenchmarkCondition condition,
        int seed)
    {
        var cacheOptions = Clone(_cacheOptions);
        cacheOptions.Enabled = condition.ExactCache || condition.SemanticCache;
        cacheOptions.SemanticEnabled = condition.SemanticCache;
        if (!cacheOptions.Enabled)
        {
            cacheOptions.SemanticEnabled = false;
        }

        var trimming = Clone(_trimmingOptions);
        trimming.Enabled = condition.Trimming;
        trimming.MaxTokensCapEnabled = condition.Trimming;

        var cacheMetrics = new CacheMetrics();
        var semanticMetrics = new SemanticMetrics();
        var trimmer = new PromptTrimmer(trimming, new TrimmingMetrics(), 1.3d);
        var chatCache = new ChatCache(
            new MemoryCacheStore(cacheOptions),
            cacheOptions,
            cacheMetrics,
            NullLogger<ChatCache>.Instance);
        var semanticCache = new SemanticCache(
            new DeterministicEmbedder(512),
            new MemorySemanticIndex(cacheOptions),
            cacheOptions,
            semanticMetrics,
            NullLogger<SemanticCache>.Instance);

        var results = new List<BenchRequestResult>(requests.Count);
        foreach (var bench in requests)
        {
            results.Add(RunOne(bench, condition, trimmer, chatCache, semanticCache));
        }

        return new BenchSeedRun(workload, condition.Id, seed, results);
    }

    private BenchRequestResult RunOne(
        BenchRequest bench,
        BenchmarkCondition condition,
        PromptTrimmer trimmer,
        IChatCache chatCache,
        ISemanticCache semanticCache)
    {
        var request = CloneRequest(bench.Request);
        var watch = Stopwatch.StartNew();

        var decision = Resolve(request, bench, condition);
        var trim = trimmer.Trim(request, decision.DeploymentName);
        request = trim.Request;
        if (trim.Changed)
        {
            var rerouted = Resolve(request, bench, condition);
            if (!string.Equals(rerouted.DeploymentName, decision.DeploymentName, StringComparison.OrdinalIgnoreCase))
            {
                trimmer.ApplyMaxTokensCap(request, rerouted.DeploymentName);
                decision = rerouted;
            }
        }

        var cacheDirective = (string?)null;
        var exactEligible = chatCache.IsEligible(request, cacheDirective);
        var semanticEligible = semanticCache.IsEligible(request, cacheDirective);
        var cacheKey = exactEligible ? chatCache.BuildKey(TenantId, decision.DeploymentName, request) : null;

        if (!exactEligible)
        {
            chatCache.RecordBypass();
        }

        if (exactEligible && !semanticEligible)
        {
            semanticCache.RecordBypass();
        }

        CacheEntry? hit = null;
        var cacheStatus = exactEligible ? "MISS" : "BYPASS";
        double? similarity = null;
        var exactHit = false;
        var semanticHit = false;

        if (cacheKey is not null)
        {
            hit = chatCache.GetAsync(cacheKey, CancellationToken.None).GetAwaiter().GetResult();
            if (hit is not null)
            {
                exactHit = true;
                cacheStatus = "HIT-EXACT";
            }
            else if (semanticEligible)
            {
                var result = semanticCache
                    .LookupAsync(TenantId, decision.DeploymentName, request, CancellationToken.None)
                    .GetAwaiter().GetResult();
                if (result is not null)
                {
                    hit = result.Entry;
                    similarity = result.Similarity;
                    semanticHit = true;
                    cacheStatus = "HIT-SEMANTIC";
                }
            }
        }

        int promptTokens;
        int completionTokens;
        decimal cost;
        var response = hit?.Response;
        if (response is null)
        {
            response = Simulate(bench, request, decision.Deployment, out promptTokens, out completionTokens, out cost);
            var entry = new CacheEntry
            {
                TenantId = TenantId,
                Deployment = decision.DeploymentName,
                Response = response,
                TokensSaved = promptTokens + completionTokens,
                CostAvoidedUsd = cost
            };

            if (cacheKey is not null && chatCache.IsStorable("stop"))
            {
                chatCache.StoreAsync(cacheKey, entry, CancellationToken.None).GetAwaiter().GetResult();
            }

            if (semanticEligible)
            {
                semanticCache
                    .StoreAsync(TenantId, decision.DeploymentName, request, entry, CancellationToken.None)
                    .GetAwaiter().GetResult();
            }
        }
        else
        {
            promptTokens = 0;
            completionTokens = 0;
            cost = 0m;
        }

        watch.Stop();

        var served = ParseAnswerKey(response.Choices.FirstOrDefault()?.Message.GetText());
        return new BenchRequestResult(
            bench.Workload,
            bench.Index,
            bench.AnswerKey,
            served,
            string.Equals(served, bench.AnswerKey, StringComparison.Ordinal),
            decision.DeploymentName,
            decision.Reason,
            cacheStatus,
            promptTokens,
            completionTokens,
            promptTokens + completionTokens,
            cost,
            trim.OriginalPromptTokens,
            trim.TrimmedPromptTokens,
            exactHit,
            semanticHit,
            similarity,
            watch.ElapsedTicks * 1_000_000L / Stopwatch.Frequency);
    }

    private RouteDecision Resolve(ChatRequest request, BenchRequest bench, BenchmarkCondition condition)
    {
        if (!condition.Routing)
        {
            var deployment = _routing.Deployments[BenchmarkConditions.PremiumModel];
            return new RouteDecision(deployment, BenchmarkConditions.PremiumModel, "baseline-direct");
        }

        request.Model = string.IsNullOrWhiteSpace(bench.RequestedModel)
            ? BenchmarkConditions.AutoModel
            : bench.RequestedModel;
        return _routingEngine.Resolve(_routing, request, null, bench.Headers);
    }

    private ChatCompletionResponse Simulate(
        BenchRequest bench,
        ChatRequest request,
        DeploymentConfig deployment,
        out int promptTokens,
        out int completionTokens,
        out decimal cost)
    {
        var content = $"Answer[{bench.AnswerKey}] Model {deployment.Model} generated a deterministic response " +
                      $"for {bench.Workload} request {bench.Index}.";
        promptTokens = TokenEstimator.EstimatePrompt(request);
        completionTokens = TokenEstimator.Estimate(content);
        var usage = new Usage
        {
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            TotalTokens = promptTokens + completionTokens,
            PromptTokensDetails = new PromptTokensDetails { CachedTokens = 0 }
        };
        cost = _pricing.CalculateCost(deployment, usage);

        return new ChatCompletionResponse
        {
            Id = $"chatcmpl-bench-{bench.Workload}-{bench.Index}",
            Created = 0,
            Model = deployment.Model ?? deployment.Deployment ?? "mock",
            Choices =
            [
                new ChatChoice
                {
                    Index = 0,
                    Message = ChatMessage.Text("assistant", content),
                    FinishReason = "stop"
                }
            ],
            Usage = usage
        };
    }

    /// <summary>Extracts the label the simulated provider embedded in its answer.</summary>
    public static string ParseAnswerKey(string? content)
    {
        const string prefix = "Answer[";
        if (string.IsNullOrEmpty(content) || !content.StartsWith(prefix, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        var end = content.IndexOf(']', prefix.Length);
        return end > prefix.Length ? content[prefix.Length..end] : string.Empty;
    }

    private static ChatRequest CloneRequest(ChatRequest request) =>
        JsonSerializer.Deserialize<ChatRequest>(
            JsonSerializer.Serialize(request, JsonDefaults.Api),
            JsonDefaults.Api)
        ?? throw new InvalidOperationException("Could not clone the benchmark request.");

    private static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(
            JsonSerializer.Serialize(value, JsonDefaults.Api),
            JsonDefaults.Api)
        ?? throw new InvalidOperationException($"Could not clone {typeof(T).Name}.");

    private static T Read<T>(JsonElement root, string section)
    {
        if (!root.TryGetProperty(section, out var element))
        {
            throw new InvalidOperationException($"appsettings.json is missing the '{section}' section.");
        }

        return JsonSerializer.Deserialize<T>(
            element.GetRawText(),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException($"The '{section}' section is empty.");
    }
}
