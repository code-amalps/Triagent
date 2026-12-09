using Triagent.Api.Authentication;

namespace Triagent.Api.Endpoints;

public static class TriagentEndpoints
{
    public static void MapTriagentEndpoints(this WebApplication app)
    {
        app.MapGet("/health/live", () => Results.Ok(new { status = "live" })).AllowAnonymous();
        app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" })).AllowAnonymous();
        app.MapAuthEndpoints();
    }
}
