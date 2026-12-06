using TokenGate.Api.Routing;
using TokenGate.Core.Models;

namespace TokenGate.Api.Endpoints;

/// <summary>OpenAI-compatible model listing.</summary>
public static class ModelsEndpoints
{
    public static IEndpointRouteBuilder MapModelsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/models", (RoutingConfigStore routing) =>
        {
            var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var data = new List<Dictionary<string, object?>>();

            foreach (var alias in routing.Current.Aliases)
            {
                if (!alias.Value.Enabled)
                {
                    continue;
                }

                data.Add(Model(alias.Key, created, "tokengate"));
            }

            foreach (var deployment in routing.Current.Deployments)
            {
                if (!deployment.Value.Enabled)
                {
                    continue;
                }

                data.Add(Model(deployment.Key, created, deployment.Value.Provider));
            }

            return Results.Json(new Dictionary<string, object?>
            {
                ["object"] = "list",
                ["data"] = data
            }, JsonDefaults.Api);
        });

        return app;
    }

    private static Dictionary<string, object?> Model(string id, long created, string owner) => new()
    {
        ["id"] = id,
        ["object"] = "model",
        ["created"] = created,
        ["owned_by"] = owner
    };
}
