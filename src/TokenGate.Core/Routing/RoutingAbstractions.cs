using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Core.Routing;

/// <summary>The result of resolving a requested model to a deployment.</summary>
public sealed record RouteDecision(
    DeploymentConfig Deployment,
    string DeploymentName,
    string Reason,
    string? Alias = null,
    string? FallbackFrom = null);

/// <summary>Resolves a requested model or alias to a deployment and explains why.</summary>
public interface IDeploymentResolver
{
    RouteDecision Resolve(
        ChatRequest request,
        string? policyOverride,
        IReadOnlyDictionary<string, string> headers);
}
