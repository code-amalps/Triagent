using TokenGate.Core.Models;
using TokenGate.Core.Routing;

namespace TokenGate.Api.Routing;

/// <summary>Resolves requests using the live routing configuration.</summary>
public sealed class DeploymentResolver : IDeploymentResolver
{
    private readonly RoutingConfigStore _store;
    private readonly RoutingEngine _engine;

    public DeploymentResolver(RoutingConfigStore store, RoutingEngine engine)
    {
        _store = store;
        _engine = engine;
    }

    public RouteDecision Resolve(
        ChatRequest request,
        string? policyOverride,
        IReadOnlyDictionary<string, string> headers) =>
        _engine.Resolve(_store.Current, request, policyOverride, headers);
}
