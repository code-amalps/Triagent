using System.Text.Json;
using Triagent.Api.Resources;
using Triagent.Application.Jobs;

namespace Triagent.Api.Jobs;

/// <summary>
/// Durable intake scheduler behind FR-004: webhook auto-run enqueues a RunExecution job in the
/// PostgreSQL job queue. The Worker claims it and calls the orchestrator with the job's correlation id.
/// </summary>
public sealed class DurableIntakeRunScheduler(IJobQueue jobQueue) : IIntakeRunScheduler
{
    public const string RunExecutionJobType = "RunExecution";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async ValueTask EnqueueTicketRunAsync(Guid tenantId, Guid ticketId, string correlationId, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new { ticketId }, JsonOptions);
        await jobQueue.EnqueueAsync(tenantId, RunExecutionJobType, payload, correlationId, cancellationToken: cancellationToken);
    }
}
