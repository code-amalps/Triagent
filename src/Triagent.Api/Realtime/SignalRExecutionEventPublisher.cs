using Microsoft.AspNetCore.SignalR;
using Triagent.Application.Orchestration;

namespace Triagent.Api.Realtime;

/// <summary>
/// Publishes the contract's server-to-client events to the tenant group derived from the
/// tenant id, never from a client-supplied value.
/// </summary>
public sealed class SignalRExecutionEventPublisher(IHubContext<ExecutionHub> hubContext) : IExecutionEventPublisher
{
    public Task PublishExecutionUpdatedAsync(Guid tenantId, Guid executionId, string status, string outcome,
        CancellationToken cancellationToken = default) =>
        hubContext.Clients.Group(ExecutionEventGroups.Tenant(tenantId))
            .SendAsync(ExecutionEventNames.ExecutionUpdated, new ExecutionUpdatedEvent(executionId, status, outcome), cancellationToken);

    public Task PublishApprovalRequestedAsync(Guid tenantId, Guid approvalId, Guid executionId, string toolName,
        CancellationToken cancellationToken = default) =>
        hubContext.Clients.Group(ExecutionEventGroups.Tenant(tenantId))
            .SendAsync(ExecutionEventNames.ApprovalRequested, new ApprovalRequestedEvent(approvalId, executionId, toolName), cancellationToken);
}
