using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Triagent.Api.Authorization;
using Triagent.Api.Errors;
using Triagent.Api.Pagination;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Jobs;
using Triagent.Application.Orchestration;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Api.Resources;

public static class ExecutionEndpoints
{
    private const string RunExecutionJobType = "RunExecution";
    private static readonly string[] ExecutionStatusValues =
    [
        ExecutionStatuses.Queued, ExecutionStatuses.Running, ExecutionStatuses.AwaitingApproval, ExecutionStatuses.Succeeded,
        ExecutionStatuses.Failed, ExecutionStatuses.Abstained, ExecutionStatuses.Cancelled
    ];
    private static readonly string[] ExecutionOutcomeValues =
    [
        ExecutionOutcomes.None, ExecutionOutcomes.Resolved, ExecutionOutcomes.Escalated, ExecutionOutcomes.Abstained
    ];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapExecutionEndpoints(this WebApplication app)
    {
        app.MapGet("/executions", async ([FromQuery] string? status, [FromQuery] string? outcome, Guid? ticketId, DateTimeOffset? from, DateTimeOffset? to,
            [AsParameters] PageRequest page, TriagentDbContext db, CancellationToken ct) =>
        {
            if (status is not null && !ExecutionStatusValues.Contains(status, StringComparer.Ordinal) ||
                outcome is not null && !ExecutionOutcomeValues.Contains(outcome, StringComparer.Ordinal) ||
                from > to)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["filters"] = ["Execution filters are invalid or exceed their supported range."]
                });
            }

            var query = db.Executions.AsNoTracking();
            if (status is not null) query = query.Where(execution => execution.Status == status);
            if (outcome is not null) query = query.Where(execution => execution.Outcome == outcome);
            if (ticketId.HasValue) query = query.Where(execution => execution.TicketId == ticketId.Value);
            if (from.HasValue) query = query.Where(execution => execution.CreatedAt >= from.Value);
            if (to.HasValue) query = query.Where(execution => execution.CreatedAt <= to.Value);
            var result = await query.OrderByDescending(execution => execution.CreatedAt).ThenByDescending(execution => execution.Id)
                .PaginateAsync(page, ct);
            return Results.Ok(new PageResult<ExecutionResponse>(result.Items.Select(ToExecution).ToArray(), result.Total, result.Page, result.PageSize));
        }).RequireAuthorization(AuthorizationPolicies.Viewer)
          .Produces<PageResult<ExecutionResponse>>()
          .ProducesValidationProblem()
          .AddEndpointFilter<ValidationEndpointFilter<PageRequest>>();

        app.MapGet("/executions/{id:guid}", async (Guid id, TriagentDbContext db, CancellationToken ct) =>
        {
            var execution = await db.Executions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
            if (execution is null) return ApiProblemDetails.NotFound();

            var steps = await db.ExecutionSteps.AsNoTracking().Where(step => step.ExecutionId == id)
                .OrderBy(step => step.Seq).ToListAsync(ct);
            var calls = await db.LlmCalls.AsNoTracking().Where(call => call.ExecutionId == id)
                .OrderBy(call => call.CreatedAt).ThenBy(call => call.Id).ToListAsync(ct);
            var approvals = await db.Approvals.AsNoTracking().Where(approval => approval.ExecutionId == id)
                .OrderBy(approval => approval.RequestedAt).ThenBy(approval => approval.Id).ToListAsync(ct);

            // Only call metadata and aggregates are returned; prompt/response text is never exposed here.
            var callSummaries = calls.Select(call => new LlmCallSummaryResponse(call.Id, call.StepId, call.Purpose, call.Provider,
                call.Model, call.PromptVersion, call.PromptTokens, call.CompletionTokens, call.CostUsd, call.LatencyMs, call.Status, call.CreatedAt)).ToArray();
            var llmSummary = new LlmCallsSummaryResponse(callSummaries.Length, calls.Sum(call => call.PromptTokens),
                calls.Sum(call => call.CompletionTokens), calls.Sum(call => call.CostUsd), calls.Sum(call => call.LatencyMs), callSummaries);

            return Results.Ok(ToExecutionDetail(execution,
                steps.Select(ToExecutionStep).ToArray(),
                llmSummary,
                approvals.Select(ToApproval).ToArray()));
        }).RequireAuthorization(AuthorizationPolicies.Viewer)
          .Produces<ExecutionDetailResponse>()
          .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapPost("/executions/{id:guid}/cancel", async (Guid id, HttpContext context, ITenantContext tenantContext, TriagentDbContext db,
            IAuditLog audit, IExecutionEventPublisher events, TimeProvider timeProvider, CancellationToken ct) =>
        {
            var tenantId = RequireTenant(tenantContext);
            var execution = await db.Executions.SingleOrDefaultAsync(row => row.Id == id, ct);
            if (execution is null) return ApiProblemDetails.NotFound();
            if (IsTerminal(execution.Status)) return Conflict("Only a non-terminal execution can be cancelled.");

            var now = timeProvider.GetUtcNow();
            var previousStatus = execution.Status;
            execution.Status = ExecutionStatuses.Cancelled;
            execution.CompletedAt = now;
            execution.Error = null;

            var pendingApprovals = await db.Approvals.Where(approval => approval.ExecutionId == id && approval.Status == "Pending").ToListAsync(ct);
            foreach (var approval in pendingApprovals)
            {
                approval.Status = "Superseded";
                approval.DecidedAt = now;
                approval.DecisionNote = "Execution cancelled.";
                WriteAudit(context, audit, "approval.superseded", "approval", approval.Id.ToString(), execution.Id, execution.CorrelationId,
                    new { approvalId = approval.Id, tool = approval.ToolName });
            }

            var pendingSteps = await db.ExecutionSteps.Where(step => step.ExecutionId == id && step.Status == ExecutionStepStatuses.Pending)
                .OrderBy(step => step.Seq).ToListAsync(ct);
            foreach (var step in pendingSteps)
            {
                step.Status = ExecutionStepStatuses.Skipped;
                step.StartedAt ??= now;
                step.EndedAt = now;
                step.LatencyMs = 0;
                step.Output = JsonSerializer.SerializeToDocument(new { skippedReason = "cancelled" }, JsonOptions);
                WriteAudit(context, audit, "step.skipped", "execution_step", step.Id.ToString(), execution.Id, execution.CorrelationId,
                    new { kind = step.Kind, seq = step.Seq, status = step.Status, reasonCode = "cancelled" });
            }

            var ticket = await db.Tickets.SingleOrDefaultAsync(row => row.Id == execution.TicketId, ct);
            if (ticket is not null && ticket.Status is "New" or "Triaging" or "AwaitingApproval")
            {
                ticket.Status = "Escalated";
                ticket.UpdatedAt = now;
            }

            WriteAudit(context, audit, "execution.cancelled", "execution", execution.Id.ToString(), execution.Id, execution.CorrelationId,
                new { previousStatus, supersededApprovals = pendingApprovals.Count, skippedSteps = pendingSteps.Count });
            await db.SaveChangesAsync(ct);
            await events.PublishExecutionUpdatedAsync(tenantId, execution.Id, execution.Status, execution.Outcome, ct);
            return Results.Ok(ToExecution(execution));
        }).RequireAuthorization(AuthorizationPolicies.Operator)
          .Produces<ExecutionResponse>()
          .ProducesProblem(StatusCodes.Status404NotFound)
          .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapPost("/executions/{id:guid}/retry", async (Guid id, HttpContext context, ITenantContext tenantContext, TriagentDbContext db,
            IExecutionPreparer orchestrator, IJobQueue jobQueue, IAuditLog audit, CancellationToken ct) =>
        {
            var tenantId = RequireTenant(tenantContext);
            var source = await db.Executions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
            if (source is null) return ApiProblemDetails.NotFound();
            if (!IsTerminal(source.Status)) return Conflict("Only a terminal execution can be retried.");
            await using var transaction = await BeginTicketGuardAsync(db, source.TicketId, ct);
            if (await HasActiveExecutionAsync(db, source.TicketId, ct))
                return Conflict("The ticket already has an active execution.");

            var correlationId = GetCorrelationId(context);
            var userId = GetUserId(context);
            var prepared = await orchestrator.PrepareAsync(source.TicketId, correlationId, userId, null, ct);
            WriteAudit(context, audit, "execution.retried", "execution", prepared.ExecutionId.ToString(), prepared.ExecutionId, correlationId,
                new { sourceExecutionId = source.Id, ticketId = source.TicketId });
            await db.SaveChangesAsync(ct);
            await jobQueue.EnqueueAsync(tenantId, RunExecutionJobType, RunJobPayload(prepared.ExecutionId, userId), correlationId,
                cancellationToken: ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return Results.Accepted($"/executions/{prepared.ExecutionId}", new RunExecutionResponse(prepared.ExecutionId));
        }).RequireAuthorization(AuthorizationPolicies.Operator)
          .Produces<RunExecutionResponse>(StatusCodes.Status202Accepted)
          .ProducesProblem(StatusCodes.Status404NotFound)
          .ProducesProblem(StatusCodes.Status409Conflict);

        app.MapPost("/tickets/{id:guid}/run", async (Guid id, [FromBody] RunTicketRequest? request, HttpContext context,
            ITenantContext tenantContext, TriagentDbContext db, IExecutionPreparer orchestrator, IJobQueue jobQueue,
            IAuditLog audit, CancellationToken ct) =>
        {
            var tenantId = RequireTenant(tenantContext);
            var ticket = await db.Tickets.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
            if (ticket is null) return ApiProblemDetails.NotFound();

            var agentId = request?.AgentId;
            if (agentId is { } requestedAgentId)
            {
                var agent = await db.Agents.AsNoTracking().SingleOrDefaultAsync(row => row.Id == requestedAgentId, ct);
                if (agent is null) return ApiProblemDetails.NotFound();
                if (!agent.IsEnabled)
                {
                    return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Unprocessable Entity",
                        detail: "The selected agent is disabled.");
                }
            }

            await using var transaction = await BeginTicketGuardAsync(db, ticket.Id, ct);
            if (await HasActiveExecutionAsync(db, ticket.Id, ct))
                return Conflict("The ticket already has an active execution.");

            var correlationId = GetCorrelationId(context);
            var userId = GetUserId(context);
            var prepared = await orchestrator.PrepareAsync(ticket.Id, correlationId, userId, agentId, ct);
            WriteAudit(context, audit, "execution.requested", "execution", prepared.ExecutionId.ToString(), prepared.ExecutionId, correlationId,
                new { ticketId = ticket.Id, agentId });
            await db.SaveChangesAsync(ct);
            await jobQueue.EnqueueAsync(tenantId, RunExecutionJobType, RunJobPayload(prepared.ExecutionId, userId), correlationId,
                cancellationToken: ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return Results.Accepted($"/executions/{prepared.ExecutionId}", new RunExecutionResponse(prepared.ExecutionId));
        }).RequireAuthorization(AuthorizationPolicies.Operator)
          .Accepts<RunTicketRequest>("application/json")
          .Produces<RunExecutionResponse>(StatusCodes.Status202Accepted)
          .ProducesProblem(StatusCodes.Status404NotFound)
          .ProducesProblem(StatusCodes.Status409Conflict)
          .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static bool IsTerminal(string status) =>
        status is ExecutionStatuses.Succeeded or ExecutionStatuses.Failed or ExecutionStatuses.Abstained or ExecutionStatuses.Cancelled;

    private static Task<bool> HasActiveExecutionAsync(TriagentDbContext db, Guid ticketId, CancellationToken ct) =>
        db.Executions.AnyAsync(row => row.TicketId == ticketId &&
            (row.Status == ExecutionStatuses.Queued || row.Status == ExecutionStatuses.Running || row.Status == ExecutionStatuses.AwaitingApproval), ct);

    /// <summary>
    /// Serializes run/retry checks and execution creation for one ticket on PostgreSQL. The transaction keeps the
    /// active-execution check, new execution/steps, request audit and job enqueue atomic across concurrent requests.
    /// </summary>
    private static async Task<IDbContextTransaction?> BeginTicketGuardAsync(TriagentDbContext db, Guid ticketId, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return null;
        var transaction = await db.Database.BeginTransactionAsync(ct);
        var lockKey = BitConverter.ToInt64(ticketId.ToByteArray(), 0);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockKey})", ct);
        return transaction;
    }

    private static string RunJobPayload(Guid executionId, Guid? initiatedByUserId) =>
        JsonSerializer.Serialize(new { executionId, initiatedByUserId }, JsonOptions);

    private static string GetCorrelationId(HttpContext context)
    {
        var candidate = context.Response.Headers["X-Correlation-Id"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(candidate)) candidate = context.TraceIdentifier;
        if (string.IsNullOrWhiteSpace(candidate)) return Guid.CreateVersion7().ToString("N");
        return candidate.Length <= 120 ? candidate : candidate[..120];
    }

    private static Guid? GetUserId(HttpContext context)
    {
        var actorId = context.User.FindFirstValue("sub") ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(actorId, out var userId) && userId != Guid.Empty ? userId : null;
    }

    private static void WriteAudit(HttpContext context, IAuditLog audit, string action, string entityType, string entityId,
        Guid executionId, string correlationId, object summary)
    {
        var actorId = context.User.FindFirstValue("sub") ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actorId)) throw new InvalidOperationException("An authenticated user identifier is required for audit writes.");
        audit.Write(new AuditWriteRequest(AuditActorType.User, actorId, action, entityType, entityId, correlationId, executionId,
            Summary: JsonSerializer.SerializeToElement(summary, JsonOptions)));
    }

    private static Guid RequireTenant(ITenantContext tenantContext) => tenantContext.TenantId
        ?? throw new InvalidOperationException("An authenticated tenant context is required.");

    private static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: detail);

    private static ExecutionResponse ToExecution(Execution execution) => new(execution.Id, execution.TicketId, execution.AgentId,
        execution.AgentVersion, execution.AgentConfigSnapshot.RootElement.Clone(), execution.Status, execution.Outcome,
        execution.CorrelationId, execution.InitiatedByUserId, execution.CreatedAt, execution.StartedAt, execution.CompletedAt,
        execution.PromptTokens, execution.CompletionTokens, execution.CostUsd, execution.Error);

    private static ExecutionDetailResponse ToExecutionDetail(Execution execution, IReadOnlyList<ExecutionStepResponse> steps,
        LlmCallsSummaryResponse llmCalls, IReadOnlyList<ExecutionApprovalResponse> approvals) => new(execution.Id, execution.TicketId,
        execution.AgentId, execution.AgentVersion, execution.AgentConfigSnapshot.RootElement.Clone(), execution.Status, execution.Outcome,
        execution.CorrelationId, execution.InitiatedByUserId, execution.CreatedAt, execution.StartedAt, execution.CompletedAt,
        execution.PromptTokens, execution.CompletionTokens, execution.CostUsd, execution.Error, steps, llmCalls, approvals);

    private static ExecutionStepResponse ToExecutionStep(ExecutionStep step) => new(step.Id, step.Seq, step.Kind, step.Name,
        step.Status, step.Input.RootElement.Clone(), step.Output.RootElement.Clone(), step.IdempotencyKey, step.Error,
        step.StartedAt, step.EndedAt, step.LatencyMs, step.TokensIn, step.TokensOut);

    private static ExecutionApprovalResponse ToApproval(Approval approval) => new(approval.Id, approval.StepId, approval.ToolName,
        approval.ProposedArgs.RootElement.Clone(), approval.ArgsHash, approval.RiskLevel, approval.Reason, approval.PolicyRuleIds,
        approval.Status, approval.RequestedAt, approval.ExpiresAt, approval.DecidedByUserId, approval.DecidedAt, approval.DecisionNote);
}

public sealed record RunTicketRequest(Guid? AgentId);
public sealed record RunExecutionResponse(Guid ExecutionId);

public sealed record ExecutionResponse(Guid Id, Guid TicketId, Guid? AgentId, int AgentVersion, JsonElement AgentConfigSnapshot,
    string Status, string Outcome, string CorrelationId, Guid? InitiatedByUserId, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt, int PromptTokens, int CompletionTokens, decimal CostUsd, string? Error);

public sealed record ExecutionStepResponse(Guid Id, int Seq, string Kind, string Name, string Status, JsonElement Input, JsonElement Output,
    string? IdempotencyKey, string? Error, DateTimeOffset? StartedAt, DateTimeOffset? EndedAt, int? LatencyMs, int? TokensIn, int? TokensOut);

public sealed record LlmCallSummaryResponse(Guid Id, Guid? StepId, string Purpose, string Provider, string Model, string PromptVersion,
    int PromptTokens, int CompletionTokens, decimal CostUsd, int LatencyMs, string Status, DateTimeOffset CreatedAt);

public sealed record LlmCallsSummaryResponse(int Count, int PromptTokens, int CompletionTokens, decimal CostUsd, int LatencyMs,
    IReadOnlyList<LlmCallSummaryResponse> Calls);

public sealed record ExecutionApprovalResponse(Guid Id, Guid? StepId, string ToolName, JsonElement ProposedArgs, string ArgsHash,
    string RiskLevel, string Reason, string[] PolicyRuleIds, string Status, DateTimeOffset RequestedAt, DateTimeOffset ExpiresAt,
    Guid? DecidedByUserId, DateTimeOffset? DecidedAt, string? DecisionNote);

public sealed record ExecutionDetailResponse(Guid Id, Guid TicketId, Guid? AgentId, int AgentVersion, JsonElement AgentConfigSnapshot,
    string Status, string Outcome, string CorrelationId, Guid? InitiatedByUserId, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt, int PromptTokens, int CompletionTokens, decimal CostUsd, string? Error,
    IReadOnlyList<ExecutionStepResponse> Steps, LlmCallsSummaryResponse LlmCalls, IReadOnlyList<ExecutionApprovalResponse> Approvals);
