using Triagent.Api.Authentication;
using Triagent.Api.Realtime;
using Triagent.Api.Resources;
using Triagent.Api.Auditing;

namespace Triagent.Api.Endpoints;

public static class TriagentEndpoints
{
    public static void MapTriagentEndpoints(this WebApplication app)
    {
        app.MapGet("/health/live", () => Results.Ok(new { status = "live" })).AllowAnonymous();
        app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" })).AllowAnonymous();
        app.MapAuthEndpoints();
        app.MapAuditEndpoints();
        app.MapResourceEndpoints();
        app.MapExecutionEndpoints();
        app.MapApprovalEndpoints();
        app.MapAdminJobEndpoints();
        app.MapConnectorEndpoints();
        app.MapWebhookEndpoints();
        app.MapRealtimeEndpoints();
    }
}
