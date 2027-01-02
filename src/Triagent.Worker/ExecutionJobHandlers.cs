using System.Text.Json;
using Triagent.Application.Jobs;
using Triagent.Application.Orchestration;

namespace Triagent.Worker;

/// <summary>
/// Worker handler for RunExecution jobs. Payloads created by intake carry { "ticketId": "..." };
/// payloads created after an execution row exists may carry { "executionId": "..." } instead.
/// Replayed or retried jobs resume the existing execution so recorded steps and idempotency keys are reused.
/// </summary>
public sealed class RunExecutionJobHandler(IExecutionOrchestrator orchestrator, ILogger<RunExecutionJobHandler> logger, IJobQueue? jobQueue = null) : IJobHandler
{
    public const string Type = "RunExecution";
    public const string ResumeType = "ResumeExecution";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public string JobType => Type;

    public async Task HandleAsync(JobLease job, CancellationToken cancellationToken)
    {
        ExecutionJobPayload payload;
        try
        {
            payload = JsonSerializer.Deserialize<ExecutionJobPayload>(job.PayloadJson, JsonOptions)
                ?? throw new JsonException("Payload deserialized to null.");
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("RunExecution job payload is not valid JSON.");
        }

        var replay = job.ReplayCount > 0 || job.Attempt > 1;
        ExecutionRunResult result;
        if (payload.ExecutionId is { } executionId && executionId != Guid.Empty)
        {
            // Link the job before running so a crash mid-execution still leaves the job traceable to its execution.
            if (jobQueue is not null) await jobQueue.AttachExecutionAsync(job.Id, job.TenantId, executionId, cancellationToken);
            result = replay
                ? await orchestrator.ReplayAsync(executionId, cancellationToken)
                : await orchestrator.RunAsync(executionId, cancellationToken);
        }
        else if (payload.TicketId is { } ticketId && ticketId != Guid.Empty)
        {
            // An earlier attempt may already have created an execution for this ticket and correlation id;
            // resume it instead of creating a second execution with fresh idempotency keys.
            var existing = await orchestrator.FindByTicketAsync(ticketId, job.CorrelationId, cancellationToken);
            if (existing is not null)
            {
                result = replay
                    ? await orchestrator.ReplayAsync(existing.ExecutionId, cancellationToken)
                    : await orchestrator.RunAsync(existing.ExecutionId, cancellationToken);
            }
            else
            {
                result = await orchestrator.StartAsync(ticketId, job.CorrelationId, payload.InitiatedByUserId, cancellationToken);
            }
        }
        else
        {
            throw new InvalidOperationException("RunExecution job payload requires a ticketId or executionId.");
        }

        if (jobQueue is not null && result.ExecutionId != Guid.Empty)
            await jobQueue.AttachExecutionAsync(job.Id, job.TenantId, result.ExecutionId, cancellationToken);
        logger.LogInformation("RunExecution job {JobId} finished with execution {ExecutionId} status {Status} outcome {Outcome}.",
            job.Id, result.ExecutionId, result.Status, result.Outcome);
    }
}

public sealed class ResumeExecutionJobHandler(IExecutionOrchestrator orchestrator, ILogger<ResumeExecutionJobHandler> logger, IJobQueue? jobQueue = null) : IJobHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public string JobType => RunExecutionJobHandler.ResumeType;

    public async Task HandleAsync(JobLease job, CancellationToken cancellationToken)
    {
        ExecutionJobPayload payload;
        try
        {
            payload = JsonSerializer.Deserialize<ExecutionJobPayload>(job.PayloadJson, JsonOptions)
                ?? throw new JsonException("Payload deserialized to null.");
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("ResumeExecution job payload is not valid JSON.");
        }

        if (payload.ExecutionId is not { } executionId || executionId == Guid.Empty)
            throw new InvalidOperationException("ResumeExecution job payload requires an executionId.");

        if (jobQueue is not null) await jobQueue.AttachExecutionAsync(job.Id, job.TenantId, executionId, cancellationToken);
        var replay = job.ReplayCount > 0 || job.Attempt > 1;
        var result = replay
            ? await orchestrator.ReplayAsync(executionId, cancellationToken)
            : await orchestrator.ResumeAsync(executionId, cancellationToken);
        if (jobQueue is not null && result.ExecutionId != Guid.Empty)
            await jobQueue.AttachExecutionAsync(job.Id, job.TenantId, result.ExecutionId, cancellationToken);
        logger.LogInformation("ResumeExecution job {JobId} finished with execution {ExecutionId} status {Status} outcome {Outcome}.",
            job.Id, result.ExecutionId, result.Status, result.Outcome);
    }
}

public sealed record ExecutionJobPayload(Guid? ExecutionId, Guid? TicketId, Guid? InitiatedByUserId);
