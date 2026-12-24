using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Triagent.Application.Orchestration;

namespace Triagent.Api.Realtime;

/// <summary>
/// Realtime hub at /hubs/executions (docs/05-API-CONTRACT.md). A connection is placed only in the
/// group derived from its own validated "tid" claim; clients have no method to choose a group, so
/// they can never subscribe to another tenant's events.
/// </summary>
[Authorize]
public sealed class ExecutionHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var tenantClaim = Context.User?.FindFirstValue("tid");
        if (!Guid.TryParse(tenantClaim, out var tenantId) || tenantId == Guid.Empty)
        {
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, ExecutionEventGroups.Tenant(tenantId));
        await base.OnConnectedAsync();
    }
}
