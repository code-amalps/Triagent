using Microsoft.EntityFrameworkCore;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Orchestration;

/// <summary>
/// Worker-side publisher: sends realtime events through PostgreSQL NOTIFY on the execution event channel.
/// The API listens on the same channel and forwards to the SignalR tenant group. Non-relational providers
/// (InMemory unit tests) are a no-op because there is no notification bus behind them.
/// </summary>
public sealed class PgNotifyExecutionEventPublisher(TriagentDbContext db) : IExecutionEventPublisher
{
    public Task PublishExecutionUpdatedAsync(Guid tenantId, Guid executionId, string status, string outcome,
        CancellationToken cancellationToken = default) =>
        PublishAsync(ExecutionEventMessage.ExecutionUpdated(tenantId, executionId, status, outcome), cancellationToken);

    public Task PublishApprovalRequestedAsync(Guid tenantId, Guid approvalId, Guid executionId, string toolName,
        CancellationToken cancellationToken = default) =>
        PublishAsync(ExecutionEventMessage.ApprovalRequested(tenantId, approvalId, executionId, toolName), cancellationToken);

    private async Task PublishAsync(ExecutionEventMessage message, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational()) return;
        var payload = message.ToJson();
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_notify({ExecutionEventChannel.Name}, {payload})", cancellationToken);
    }
}
