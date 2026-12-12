using TokenGate.Core.Configuration;

namespace TokenGate.Core.Routing;

/// <summary>
/// Validates a routing configuration before it is applied. Returns human-readable errors;
/// an empty list means the configuration is safe to serve traffic.
/// </summary>
public static class RoutingConfigValidator
{
    public static IReadOnlyList<string> Validate(
        RoutingOptions options,
        IReadOnlyCollection<string>? allowedProviderHosts = null)
    {
        var errors = new List<string>();

        if (allowedProviderHosts is not null)
        {
            errors.AddRange(ProviderHostPolicy.Validate(options, allowedProviderHosts));
        }

        if (options.Deployments.Count == 0)
        {
            errors.Add("At least one deployment must be configured.");
        }

        foreach (var pair in options.Deployments)
        {
            var deployment = pair.Value;
            if (string.IsNullOrWhiteSpace(deployment.Provider))
            {
                errors.Add($"Deployment '{pair.Key}' must set a provider.");
            }

            if (deployment.Price.InPer1M < 0 ||
                deployment.Price.OutPer1M < 0 ||
                (deployment.Price.CachedInPer1M ?? 0m) < 0m)
            {
                errors.Add($"Deployment '{pair.Key}' has a negative price.");
            }

            if (deployment.TimeoutSeconds <= 0)
            {
                errors.Add($"Deployment '{pair.Key}' must have a positive timeout.");
            }
        }

        if (!string.IsNullOrWhiteSpace(options.DefaultDeployment) &&
            !CanResolve(options, options.DefaultDeployment, new HashSet<string>(StringComparer.OrdinalIgnoreCase), out var defaultError))
        {
            errors.Add($"DefaultDeployment: {defaultError}");
        }

        foreach (var pair in options.Aliases)
        {
            var alias = pair.Value;
            if (!alias.Enabled)
            {
                continue;
            }

            if (alias.Chain.Count == 0 &&
                string.IsNullOrWhiteSpace(alias.Policy) &&
                string.IsNullOrWhiteSpace(alias.Experiment))
            {
                errors.Add($"Alias '{pair.Key}' must define a chain, policy or experiment.");
            }

            foreach (var target in alias.Chain)
            {
                if (!CanResolve(options, target, new HashSet<string>(StringComparer.OrdinalIgnoreCase), out var error))
                {
                    errors.Add($"Alias '{pair.Key}' chain: {error}");
                }
            }

            if (!string.IsNullOrWhiteSpace(alias.Policy) && !options.Policies.ContainsKey(alias.Policy))
            {
                errors.Add($"Alias '{pair.Key}' references unknown policy '{alias.Policy}'.");
            }

            if (!string.IsNullOrWhiteSpace(alias.Experiment) && !options.Experiments.ContainsKey(alias.Experiment))
            {
                errors.Add($"Alias '{pair.Key}' references unknown experiment '{alias.Experiment}'.");
            }
        }

        foreach (var pair in options.Policies)
        {
            var policy = pair.Value;
            if (string.IsNullOrWhiteSpace(policy.Default))
            {
                errors.Add($"Policy '{pair.Key}' must set a default.");
            }
            else if (!CanResolve(options, policy.Default, new HashSet<string>(StringComparer.OrdinalIgnoreCase), out var error))
            {
                errors.Add($"Policy '{pair.Key}' default: {error}");
            }

            for (var index = 0; index < policy.Rules.Count; index++)
            {
                var rule = policy.Rules[index];
                if (string.IsNullOrWhiteSpace(rule.Use))
                {
                    errors.Add($"Policy '{pair.Key}' rule {index} must set 'use'.");
                }
                else if (!CanResolve(options, rule.Use, new HashSet<string>(StringComparer.OrdinalIgnoreCase), out var error))
                {
                    errors.Add($"Policy '{pair.Key}' rule {index}: {error}");
                }

                if (rule.When.PromptTokensLt is <= 0)
                {
                    errors.Add($"Policy '{pair.Key}' rule {index} promptTokensLt must be positive.");
                }

                if (!string.IsNullOrWhiteSpace(rule.When.HeaderValue) && string.IsNullOrWhiteSpace(rule.When.Header))
                {
                    errors.Add($"Policy '{pair.Key}' rule {index} sets headerValue without header.");
                }
            }
        }

        foreach (var pair in options.Experiments)
        {
            var experiment = pair.Value;
            if (experiment.Variants.Count == 0)
            {
                errors.Add($"Experiment '{pair.Key}' must define variants.");
            }

            foreach (var variant in experiment.Variants)
            {
                if (variant.Value <= 0)
                {
                    errors.Add($"Experiment '{pair.Key}' variant '{variant.Key}' must have a positive weight.");
                }

                if (!CanResolve(options, variant.Key, new HashSet<string>(StringComparer.OrdinalIgnoreCase), out var error))
                {
                    errors.Add($"Experiment '{pair.Key}' variant '{variant.Key}': {error}");
                }
            }
        }

        return errors;
    }

    private static bool CanResolve(
        RoutingOptions options,
        string? target,
        HashSet<string> visiting,
        out string? error)
    {
        target = target?.Trim() ?? string.Empty;
        if (target.Length == 0)
        {
            error = "an empty target is not valid.";
            return false;
        }

        if (options.Deployments.TryGetValue(target, out var deployment))
        {
            error = deployment.Enabled ? null : $"deployment '{target}' is disabled.";
            return deployment.Enabled;
        }

        if (options.Aliases.TryGetValue(target, out var alias))
        {
            if (!alias.Enabled)
            {
                error = $"alias '{target}' is disabled.";
                return false;
            }

            var key = "alias:" + target;
            if (!visiting.Add(key))
            {
                error = $"alias '{target}' forms a cycle.";
                return false;
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(alias.Policy))
                {
                    return CanResolvePolicy(options, alias.Policy, visiting, out error);
                }

                if (!string.IsNullOrWhiteSpace(alias.Experiment))
                {
                    return CanResolveExperiment(options, alias.Experiment, visiting, out error);
                }

                if (alias.Chain.Count == 0)
                {
                    error = $"alias '{target}' has no chain, policy or experiment.";
                    return false;
                }

                foreach (var entry in alias.Chain)
                {
                    if (!CanResolve(options, entry, visiting, out error))
                    {
                        return false;
                    }
                }

                error = null;
                return true;
            }
            finally
            {
                visiting.Remove(key);
            }
        }

        if (options.Experiments.ContainsKey(target))
        {
            return CanResolveExperiment(options, target, visiting, out error);
        }

        error = $"target '{target}' does not exist.";
        return false;
    }

    private static bool CanResolvePolicy(
        RoutingOptions options,
        string policyName,
        HashSet<string> visiting,
        out string? error)
    {
        if (!options.Policies.TryGetValue(policyName, out var policy))
        {
            error = $"policy '{policyName}' does not exist.";
            return false;
        }

        var key = "policy:" + policyName;
        if (!visiting.Add(key))
        {
            error = $"policy '{policyName}' forms a cycle.";
            return false;
        }

        try
        {
            foreach (var rule in policy.Rules)
            {
                if (!CanResolve(options, rule.Use, visiting, out error))
                {
                    return false;
                }
            }

            if (!CanResolve(options, policy.Default, visiting, out error))
            {
                return false;
            }

            error = null;
            return true;
        }
        finally
        {
            visiting.Remove(key);
        }
    }

    private static bool CanResolveExperiment(
        RoutingOptions options,
        string experimentName,
        HashSet<string> visiting,
        out string? error)
    {
        if (!options.Experiments.TryGetValue(experimentName, out var experiment))
        {
            error = $"experiment '{experimentName}' does not exist.";
            return false;
        }

        if (!experiment.Enabled)
        {
            error = $"experiment '{experimentName}' is disabled.";
            return false;
        }

        var key = "experiment:" + experimentName;
        if (!visiting.Add(key))
        {
            error = $"experiment '{experimentName}' forms a cycle.";
            return false;
        }

        try
        {
            if (experiment.Variants.Count == 0)
            {
                error = $"experiment '{experimentName}' has no variants.";
                return false;
            }

            foreach (var variant in experiment.Variants)
            {
                if (variant.Value <= 0)
                {
                    error = $"experiment '{experimentName}' variant '{variant.Key}' must have a positive weight.";
                    return false;
                }

                if (!CanResolve(options, variant.Key, visiting, out error))
                {
                    return false;
                }
            }

            error = null;
            return true;
        }
        finally
        {
            visiting.Remove(key);
        }
    }
}
