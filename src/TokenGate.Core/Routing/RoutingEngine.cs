using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;
using TokenGate.Core.Tokens;

namespace TokenGate.Core.Routing;

/// <summary>
/// Pure routing resolution: aliases, policies, experiments and fallback chains. Keeping this
/// engine free of hosting concerns lets the rule engine and experiment split be unit tested
/// without booting the API.
/// </summary>
public sealed class RoutingEngine
{
    public RouteDecision Resolve(
        RoutingOptions options,
        ChatRequest request,
        string? policyOverride,
        IReadOnlyDictionary<string, string> headers)
    {
        if (string.IsNullOrWhiteSpace(request.Model))
        {
            throw GatewayException.InvalidRequest("The 'model' field is required.", "model", "model_required");
        }

        var model = request.Model.Trim();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (TryGetDeployment(options, model, out var deploymentName, out var deployment))
        {
            return new RouteDecision(deployment, deploymentName, "direct");
        }

        if (options.Aliases.TryGetValue(model, out var alias) && alias.Enabled)
        {
            if (!string.IsNullOrWhiteSpace(policyOverride) || !string.IsNullOrWhiteSpace(alias.Policy))
            {
                var policyName = string.IsNullOrWhiteSpace(policyOverride) ? alias.Policy! : policyOverride!;
                var resolved = ResolvePolicy(options, policyName, request, headers, visiting);
                return ToDecision(resolved, alias: model);
            }

            if (!string.IsNullOrWhiteSpace(alias.Experiment))
            {
                var resolved = ResolveExperiment(options, alias.Experiment, request, headers, visiting);
                if (resolved is not null)
                {
                    return ToDecision(resolved, alias: model);
                }
            }

            if (alias.Chain.Count > 0)
            {
                var resolved = ExpandChain(options, alias.Chain, request, headers, visiting);
                if (resolved is not null)
                {
                    return ToDecision(resolved with { Reason = $"alias:{model}" }, alias: model);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(policyOverride))
        {
            var resolved = ResolvePolicy(options, policyOverride, request, headers, visiting);
            return ToDecision(resolved, alias: model);
        }

        if (!string.IsNullOrWhiteSpace(options.DefaultDeployment) &&
            ExpandTarget(options, options.DefaultDeployment, request, headers, visiting) is { } defaultResolution)
        {
            return ToDecision(defaultResolution with { Reason = "default" }, alias: null);
        }

        throw GatewayException.ModelNotFound(model);
    }

    private static RouteDecision ToDecision(ChainResolution resolution, string? alias)
    {
        var first = resolution.Candidates[0];
        return new RouteDecision(
            first.Deployment,
            first.DeploymentName,
            resolution.Reason ?? "target",
            Alias: alias,
            Candidates: resolution.Candidates,
            Variant: resolution.Variant ?? first.Variant);
    }

    private static ChainResolution ResolvePolicy(
        RoutingOptions options,
        string policyName,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers,
        HashSet<string> visiting)
    {
        if (!options.Policies.TryGetValue(policyName, out var policy))
        {
            throw GatewayException.InvalidRequest(
                $"Unknown routing policy '{policyName}'.",
                "x-tg-route-policy",
                "unknown_policy");
        }

        var key = "policy:" + policyName;
        if (!visiting.Add(key))
        {
            throw GatewayException.InvalidRequest(
                $"Routing policy '{policyName}' forms a cycle.",
                "x-tg-route-policy",
                "policy_cycle");
        }

        try
        {
            var promptTokens = TokenEstimator.EstimatePrompt(request);
            for (var index = 0; index < policy.Rules.Count; index++)
            {
                var rule = policy.Rules[index];
                if (!Matches(rule.When, request, headers, promptTokens))
                {
                    continue;
                }

                var resolved = ExpandTarget(options, rule.Use, request, headers, visiting);
                if (resolved is not null)
                {
                    return resolved with { Reason = $"policy:{policyName}:rule:{index}" };
                }
            }

            var fallback = ExpandTarget(options, policy.Default, request, headers, visiting);
            if (fallback is not null)
            {
                return fallback with { Reason = $"policy:{policyName}:default" };
            }

            throw GatewayException.ModelNotFound(policy.Default);
        }
        finally
        {
            visiting.Remove(key);
        }
    }

    private static ChainResolution? ResolveExperiment(
        RoutingOptions options,
        string experimentName,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers,
        HashSet<string> visiting)
    {
        if (!options.Experiments.TryGetValue(experimentName, out var experiment) || !experiment.Enabled)
        {
            return null;
        }

        var key = "experiment:" + experimentName;
        if (!visiting.Add(key))
        {
            return null;
        }

        try
        {
            var stickyKey = GetStickyKey(experiment, request, headers);
            var variant = ExperimentSelector.Select(experiment, stickyKey);
            if (variant is null)
            {
                return null;
            }

            var resolved = ExpandTarget(options, variant, request, headers, visiting);
            if (resolved is null)
            {
                return null;
            }

            var candidates = resolved.Candidates
                .Select(candidate => candidate with { Variant = variant })
                .ToList();

            return new ChainResolution(
                candidates,
                $"experiment:{experimentName}:{variant}",
                variant);
        }
        finally
        {
            visiting.Remove(key);
        }
    }

    private static ChainResolution? ExpandChain(
        RoutingOptions options,
        IReadOnlyList<string> targets,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers,
        HashSet<string> visiting)
    {
        var candidates = new List<RouteCandidate>();
        string? variant = null;

        foreach (var target in targets)
        {
            var resolved = ExpandTarget(options, target, request, headers, visiting);
            if (resolved is null)
            {
                continue;
            }

            candidates.AddRange(resolved.Candidates);
            variant ??= resolved.Variant;
        }

        return candidates.Count == 0 ? null : new ChainResolution(candidates, null, variant);
    }

    private static ChainResolution? ExpandTarget(
        RoutingOptions options,
        string target,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers,
        HashSet<string> visiting)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        target = target.Trim();

        if (TryGetDeployment(options, target, out var deploymentName, out var deployment))
        {
            return new ChainResolution([new RouteCandidate(deploymentName, deployment)], null, null);
        }

        if (options.Aliases.TryGetValue(target, out var alias) && alias.Enabled)
        {
            var key = "alias:" + target;
            if (!visiting.Add(key))
            {
                return null;
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(alias.Policy))
                {
                    return ResolvePolicy(options, alias.Policy, request, headers, visiting);
                }

                if (!string.IsNullOrWhiteSpace(alias.Experiment))
                {
                    return ResolveExperiment(options, alias.Experiment, request, headers, visiting);
                }

                return ExpandChain(options, alias.Chain, request, headers, visiting);
            }
            finally
            {
                visiting.Remove(key);
            }
        }

        if (options.Experiments.ContainsKey(target))
        {
            return ResolveExperiment(options, target, request, headers, visiting);
        }

        return null;
    }

    private static string GetStickyKey(
        ExperimentConfig experiment,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers)
    {
        var headerName = string.IsNullOrWhiteSpace(experiment.StickyHeader)
            ? "x-tg-user"
            : experiment.StickyHeader!;

        if (headers.TryGetValue(headerName, out var headerValue) && !string.IsNullOrWhiteSpace(headerValue))
        {
            return headerValue;
        }

        if (!string.IsNullOrWhiteSpace(request.User))
        {
            return request.User!;
        }

        var text = request.GetLastUserText();
        return text.Length > 0 ? $"{request.Model}|{text}" : "anonymous";
    }

    private static bool TryGetDeployment(
        RoutingOptions options,
        string name,
        out string deploymentName,
        out DeploymentConfig deployment)
    {
        foreach (var pair in options.Deployments)
        {
            if (!string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!pair.Value.Enabled)
            {
                break;
            }

            deploymentName = pair.Key;
            deployment = pair.Value;
            return true;
        }

        deploymentName = string.Empty;
        deployment = null!;
        return false;
    }

    private static bool Matches(
        RuleCondition when,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers,
        int promptTokens)
    {
        if (when.Tag is not null)
        {
            var tags = GetHeader(headers, "x-tg-tags")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!tags.Contains(when.Tag, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (when.PromptTokensLt is not null && promptTokens >= when.PromptTokensLt)
        {
            return false;
        }

        if (when.HasTools is not null && request.HasTools != when.HasTools)
        {
            return false;
        }

        if (when.Header is not null)
        {
            var value = GetHeader(headers, when.Header);
            if (value.Length == 0)
            {
                return false;
            }

            if (when.HeaderValue is not null &&
                !string.Equals(value, when.HeaderValue, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (when.App is not null &&
            !string.Equals(GetHeader(headers, "x-tg-app"), when.App, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (when.Feature is not null &&
            !string.Equals(GetHeader(headers, "x-tg-feature"), when.Feature, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static string GetHeader(IReadOnlyDictionary<string, string> headers, string name) =>
        headers.TryGetValue(name, out var value) ? value : string.Empty;

    private sealed record ChainResolution(
        IReadOnlyList<RouteCandidate> Candidates,
        string? Reason,
        string? Variant);
}
