using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Core.Routing;

/// <summary>One deployment that can serve a request, in fallback order.</summary>
public sealed record RouteCandidate(
    string DeploymentName,
    DeploymentConfig Deployment,
    string? Variant = null);

/// <summary>The result of resolving a requested model to an ordered set of deployments.</summary>
public sealed record RouteDecision(
    DeploymentConfig Deployment,
    string DeploymentName,
    string Reason,
    string? Alias = null,
    string? FallbackFrom = null,
    IReadOnlyList<RouteCandidate>? Candidates = null,
    string? Variant = null)
{
    /// <summary>The ordered candidate list, always containing at least the primary deployment.</summary>
    public IReadOnlyList<RouteCandidate> Chain =>
        Candidates is { Count: > 0 }
            ? Candidates
            : [new RouteCandidate(DeploymentName, Deployment, Variant)];

    /// <summary>Returns a copy of this decision pointing at a candidate that actually served the call.</summary>
    public RouteDecision ServedBy(RouteCandidate candidate, string? fallbackFrom) => this with
    {
        Deployment = candidate.Deployment,
        DeploymentName = candidate.DeploymentName,
        FallbackFrom = fallbackFrom ?? FallbackFrom,
        Variant = candidate.Variant ?? Variant
    };
}

/// <summary>Resolves a requested model or alias to a deployment and explains why.</summary>
public interface IDeploymentResolver
{
    RouteDecision Resolve(
        ChatRequest request,
        string? policyOverride,
        IReadOnlyDictionary<string, string> headers);
}
