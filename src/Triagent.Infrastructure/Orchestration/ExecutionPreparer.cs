using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Triagent.Application.Auditing;
using Triagent.Application.Orchestration;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Orchestration;

/// <summary>Creates the ten persisted pipeline steps for a new execution (docs/06 section 1).</summary>
public static class ExecutionPipeline
{
    public static void AddSteps(TriagentDbContext db, Execution execution, Guid tenantId)
    {
        for (var index = 0; index < ExecutionStepKinds.All.Count; index++)
        {
            var kind = ExecutionStepKinds.All[index];
            db.ExecutionSteps.Add(new ExecutionStep
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                ExecutionId = execution.Id,
                Seq = index + 1,
                Kind = kind,
                Name = kind,
                Status = ExecutionStepStatuses.Pending,
                Input = JsonDocument.Parse("{}"),
                Output = JsonDocument.Parse("{}")
            });
        }
    }
}

/// <summary>
/// Persists a new Queued execution with its steps and agent snapshot without running it.
/// Used by the API (manual run, retry) and by the orchestrator's StartAsync/Worker ticket payload path,
/// so both entry points create identical execution rows.
/// </summary>
public sealed class ExecutionPreparer(
    TriagentDbContext db,
    ITenantContext tenantContext,
    IAuditLog audit,
    TimeProvider timeProvider,
    IExecutionEventPublisher? eventPublisher = null,
    ILogger<ExecutionPreparer>? logger = null) : IExecutionPreparer
{
    private const string OrchestratorActor = "orchestrator";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<ExecutionRunResult> PrepareAsync(Guid ticketId, string? correlationId = null, Guid? initiatedByUserId = null,
        Guid? agentId = null, CancellationToken cancellationToken = default)
    {
        var tenantId = tenantContext.TenantId is { } scopedTenantId && scopedTenantId != Guid.Empty
            ? scopedTenantId
            : throw new InvalidOperationException("A tenant context is required to run an execution.");
        var now = timeProvider.GetUtcNow();
        var ticket = await db.Tickets.SingleOrDefaultAsync(row => row.Id == ticketId, cancellationToken)
            ?? throw new InvalidOperationException("Ticket not found for the current tenant.");
        var correlation = NormalizeCorrelationId(correlationId);
        var agent = agentId is { } requestedAgentId
            ? await db.Agents.SingleOrDefaultAsync(row => row.Id == requestedAgentId && row.IsEnabled, cancellationToken)
            : await db.Agents.Where(row => row.IsDefault && row.IsEnabled).OrderBy(row => row.Id).FirstOrDefaultAsync(cancellationToken);
        if (agentId is not null && agent is null)
            throw new InvalidOperationException("The selected agent is not available for the current tenant.");

        var execution = new Execution
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            TicketId = ticket.Id,
            AgentId = agent?.Id,
            AgentVersion = agent?.Version ?? 0,
            AgentConfigSnapshot = agent is null
                ? JsonDocument.Parse("{}")
                : JsonSerializer.SerializeToDocument(new AgentSnapshot(agent.Id, agent.Name, agent.Version, agent.SystemPrompt,
                    agent.Model, (double)agent.Temperature, agent.AllowedTools), JsonOptions),
            Status = ExecutionStatuses.Queued,
            Outcome = ExecutionOutcomes.None,
            CorrelationId = correlation,
            InitiatedByUserId = initiatedByUserId,
            CreatedAt = now
        };
        db.Executions.Add(execution);
        ExecutionPipeline.AddSteps(db, execution, tenantId);

        audit.Write(new AuditWriteRequest(AuditActorType.System, OrchestratorActor, "execution.created", "execution", execution.Id.ToString(),
            correlation, execution.Id, Summary: JsonSerializer.SerializeToElement(new
            {
                ticketId = ticket.Id, agentId = agent?.Id, agentVersion = agent?.Version, status = ExecutionStatuses.Queued
            }, JsonOptions)));
        await db.SaveChangesAsync(cancellationToken);
        await PublishExecutionUpdatedAsync(execution);
        return new ExecutionRunResult(execution.Id, execution.TicketId, execution.Status, execution.Outcome, false);
    }

    private async Task PublishExecutionUpdatedAsync(Execution execution)
    {
        try
        {
            await (eventPublisher ?? NoOpExecutionEventPublisher.Instance).PublishExecutionUpdatedAsync(
                execution.TenantId, execution.Id, execution.Status, execution.Outcome, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger?.LogWarning(exception, "Publishing ExecutionUpdated for execution {ExecutionId} failed.", execution.Id);
        }
    }

    private static string NormalizeCorrelationId(string? correlationId)
    {
        if (string.IsNullOrWhiteSpace(correlationId)) return Guid.CreateVersion7().ToString("N");
        var trimmed = correlationId.Trim();
        if (trimmed.Length > 120) throw new ArgumentException("A correlation id may be at most 120 characters.", nameof(correlationId));
        return trimmed;
    }

    // Must stay shape-compatible with ExecutionOrchestrator's private AgentSnapshot record.
    private sealed record AgentSnapshot(Guid? AgentId, string? Name, int Version, string? SystemPrompt, string? Model,
        double Temperature, string[]? AllowedTools);
}
