using System.Text.Json;
using Triagent.Application.Jobs;
using Triagent.Application.Orchestration;

namespace Triagent.Worker;

/// <summary>
/// Worker handler for RunExecution jobs. Payloads created by intake carry { "ticketId": "..." };
/// payloads created after an execution row exists may carry { "executionId": "..." } instead.
/// </summary>
public sealed class RunExecutionJobHandler(IExecutionOrchestrator orchestrator, ILogger<RunExecutionJobHandler> logger) : IJobHandler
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

        ExecutionRunResult result;
        if (payload.ExecutionId is { } executionId && executionId != Guid.Empty)
        {
            result = await orchestrator.RunAsync(executionId, cancellationToken);
        }
        else if (payload.TicketId is { } ticketId && ticketId != Guid.Empty)
        {
            result = await orchestrator.StartAsync(ticketId, job.CorrelationId, payload.InitiatedByUserId, cancellationToken);
        }
        else
        {
            throw new InvalidOperationException("RunExecution job payload requires a ticketId or executionId.");
        }

        logger.LogInformation("RunExecution job {JobId} finished with execution {ExecutionId} status {Status} outcome {Outcome}.",
            job.Id, result.ExecutionId, result.Status, result.Outcome);
    }
}

public sealed class ResumeExecutionJobHandler(IExecutionOrchestrator orchestrator, ILogger<ResumeExecutionJobHandler> logger) : IJobHandler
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

        var result = await orchestrator.ResumeAsync(executionId, cancellationToken);
        logger.LogInformation("ResumeExecution job {JobId} finished with execution {ExecutionId} status {Status} outcome {Outcome}.",
            job.Id, result.ExecutionId, result.Status, result.Outcome);
    }
}

public sealed record ExecutionJobPayload(Guid? ExecutionId, Guid? TicketId, Guid? InitiatedByUserId);
