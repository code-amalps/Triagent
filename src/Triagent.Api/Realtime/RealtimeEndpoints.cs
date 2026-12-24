using Triagent.Api.Authorization;
using Triagent.Application.Orchestration;

namespace Triagent.Api.Realtime;

public static class RealtimeEndpoints
{
    public static void MapRealtimeEndpoints(this WebApplication app)
    {
        app.MapHub<ExecutionHub>(ExecutionEventGroups.HubPath).RequireAuthorization(AuthorizationPolicies.Viewer);
    }
}
