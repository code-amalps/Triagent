using Microsoft.Extensions.Options;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;
using TokenGate.Core.Routing;
using TokenGate.Core.Tokens;

namespace TokenGate.Api.Routing;

/// <summary>Resolves aliases and policies to concrete deployments using the configured routing table.</summary>
public sealed class DeploymentResolver : IDeploymentResolver
{
    private readonly RoutingOptions _options;

    public DeploymentResolver(IOptionsMonitor<RoutingOptions> options)
    {
        _options = options.CurrentValue;
    }

    public RouteDecision Resolve(
        ChatRequest request,
        string? policyOverride,
        IReadOnlyDictionary<string, string> headers)
    {
        if (string.IsNullOrWhiteSpace(request.Model))
        {
            throw GatewayException.InvalidRequest("The 'model' field is required.", "model", "model_required");
        }

        var model = request.Model.Trim();

        if (TryGetDeployment(model, out var deploymentName, out var deployment))
        {
            return new RouteDecision(deployment, deploymentName, "direct");
        }

        if (_options.Aliases.TryGetValue(model, out var alias))
        {
            if (alias.Policy is not null || policyOverride is not null)
            {
                var policyName = policyOverride ?? alias.Policy!;
                var policyDecision = ResolvePolicy(policyName, request, headers);
                return policyDecision with { Alias = model };
            }

            if (alias.Chain.Count > 0)
            {
                var target = alias.Chain[0];
                if (TryResolveTarget(target, request, headers, out var decision))
                {
                    return decision with { Reason = $"alias:{model}", Alias = model };
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(policyOverride))
        {
            return ResolvePolicy(policyOverride, request, headers) with { Alias = model };
        }

        if (!string.IsNullOrWhiteSpace(_options.DefaultDeployment) &&
            TryGetDeployment(_options.DefaultDeployment, out var defaultName, out var defaultDeployment))
        {
            return new RouteDecision(defaultDeployment, defaultName, "default");
        }

        throw GatewayException.ModelNotFound(model);
    }

    private RouteDecision ResolvePolicy(
        string policyName,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers)
    {
        if (!_options.Policies.TryGetValue(policyName, out var policy))
        {
            throw GatewayException.InvalidRequest($"Unknown routing policy '{policyName}'.", "x-tg-route-policy", "unknown_policy");
        }

        var promptTokens = TokenEstimator.EstimatePrompt(request);
        for (var index = 0; index < policy.Rules.Count; index++)
        {
            var rule = policy.Rules[index];
            if (!Matches(rule.When, request, headers, promptTokens))
            {
                continue;
            }

            if (TryResolveTarget(rule.Use, request, headers, out var target))
            {
                return target with { Reason = $"policy:{policyName}:rule:{index}" };
            }
        }

        if (TryResolveTarget(policy.Default, request, headers, out var fallback))
        {
            return fallback with { Reason = $"policy:{policyName}:default" };
        }

        throw GatewayException.ModelNotFound(policy.Default);
    }

    private bool TryResolveTarget(
        string target,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers,
        out RouteDecision decision)
    {
        if (TryGetDeployment(target, out var deploymentName, out var deployment))
        {
            decision = new RouteDecision(deployment, deploymentName, "target");
            return true;
        }

        if (_options.Aliases.TryGetValue(target, out var alias))
        {
            if (alias.Policy is not null)
            {
                decision = ResolvePolicy(alias.Policy, request, headers);
                return true;
            }

            if (alias.Chain.Count > 0 &&
                TryGetDeployment(alias.Chain[0], out var chainName, out var chainDeployment))
            {
                decision = new RouteDecision(chainDeployment, chainName, "alias");
                return true;
            }
        }

        decision = null!;
        return false;
    }

    private bool TryGetDeployment(string name, out string deploymentName, out DeploymentConfig deployment)
    {
        foreach (var pair in _options.Deployments)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                if (!pair.Value.Enabled)
                {
                    break;
                }

                deploymentName = pair.Key;
                deployment = pair.Value;
                return true;
            }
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
}
