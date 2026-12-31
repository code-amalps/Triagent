using System.Security.Claims;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Triagent.Api.Authorization;
using Triagent.Api.Errors;
using Triagent.Api.Pagination;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Jobs;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Api.Resources;

public static class ApprovalEndpoints
{
    private const int MaxNoteLength = 2000;
    private const string ResumeExecutionJobType = "ResumeExecution";
    private static readonly string[] ApprovalStatusValues = ["Pending", "Approved", "Rejected", "Expired", "Superseded"];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapApprovalEndpoints(this WebApplication app)
    {
        app.MapGet("/approvals", async ([FromQuery] string? status, [AsParameters] PageRequest page, TriagentDbContext db,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (status is not null && !ApprovalStatusValues.Contains(status, StringComparer.Ordinal))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["filters"] = ["Approval filters are invalid or exceed their supported range."]
                });
            }

            var query = db.Approvals.AsNoTracking();
            if (status is not null) query = query.Where(approval => approval.Status == status);
            var result = await query.OrderByDescending(approval => approval.RequestedAt).ThenByDescending(approval => approval.Id)
                .PaginateAsync(page, ct);
            var now = timeProvider.GetUtcNow();
            return Results.Ok(new PageResult<ApprovalResponse>(result.Items.Select(approval => ToApproval(approval, now)).ToArray(),
                result.Total, result.Page, result.PageSize));
        }).RequireAuthorization(AuthorizationPolicies.Approver)
          .Produces<PageResult<ApprovalResponse>>()
          .ProducesValidationProblem()
          .AddEndpointFilter<ValidationEndpointFilter<PageRequest>>();

        app.MapGet("/approvals/{id:guid}", async (Guid id, TriagentDbContext db, TimeProvider timeProvider, CancellationToken ct) =>
        {
            var approval = await db.Approvals.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
            if (approval is null) return ApiProblemDetails.NotFound();

            var execution = await db.Executions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == approval.ExecutionId, ct);
            if (execution is null) return ApiProblemDetails.NotFound();
            var ticket = await db.Tickets.AsNoTracking().SingleOrDefaultAsync(row => row.Id == execution.TicketId, ct);
            if (ticket is null) return ApiProblemDetails.NotFound();
            var lookup = await db.ExecutionSteps.AsNoTracking()
                .SingleOrDefaultAsync(step => step.ExecutionId == execution.Id && step.Kind == "Lookup", ct);

            var now = timeProvider.GetUtcNow();
            return Results.Ok(ToDetail(approval, execution, ticket, lookup, now));
        }).RequireAuthorization(AuthorizationPolicies.Approver)
          .Produces<ApprovalDetailResponse>()
          .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapPost("/approvals/{id:guid}/approve", async (Guid id, [FromBody] ApproveApprovalRequest? request, HttpContext context,
            ITenantContext tenantContext, TriagentDbContext db, IJobQueue jobQueue, IAuditLog audit, TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            await using var transaction = await BeginApprovalGuardAsync(db, id, ct);
            var approval = await db.Approvals.SingleOrDefaultAsync(row => row.Id == id, ct);
            if (approval is null) return await CommitAndReturnAsync(transaction, ApiProblemDetails.NotFound(), ct);

            var check = await CheckDecisionAsync(context, tenantContext, db, audit, jobQueue, timeProvider, approval, "approved", ct);
            if (check.Error is not null) return await CommitAndReturnAsync(transaction, check.Error, ct);

            var now = timeProvider.GetUtcNow();
            var note = NormalizeNote(request?.Note);
            approval.Status = "Approved";
            approval.DecidedByUserId = check.UserId;
            approval.DecidedAt = now;
            approval.DecisionNote = note;
            WriteAudit(audit, check.ActorId, "approval.approved", approval, check.ExecutionId, check.CorrelationId,
                new { approvalId = approval.Id, tool = approval.ToolName, decision = "Approved", notePresent = note is not null, noteLength = note?.Length ?? 0 });
            await db.SaveChangesAsync(ct);
            await jobQueue.EnqueueAsync(check.TenantId, ResumeExecutionJobType, ResumeJobPayload(check.ExecutionId), check.CorrelationId,
                cancellationToken: ct);
            return await CommitAndReturnAsync(transaction, Results.Ok(ToApproval(approval, now)), ct);
        }).RequireAuthorization(AuthorizationPolicies.Approver)
          .Accepts<ApproveApprovalRequest>("application/json")
          .Produces<ApprovalResponse>()
          .ProducesProblem(StatusCodes.Status403Forbidden)
          .ProducesProblem(StatusCodes.Status404NotFound)
          .ProducesProblem(StatusCodes.Status409Conflict)
          .AddEndpointFilter<ValidationEndpointFilter<ApproveApprovalRequest>>();

        app.MapPost("/approvals/{id:guid}/reject", async (Guid id, [FromBody] RejectApprovalRequest? request, HttpContext context,
            ITenantContext tenantContext, TriagentDbContext db, IJobQueue jobQueue, IAuditLog audit, TimeProvider timeProvider,
            CancellationToken ct) =>
        {
            if (request is null || string.IsNullOrWhiteSpace(request.Note))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["note"] = ["A rejection note is required."]
                });
            }

            await using var transaction = await BeginApprovalGuardAsync(db, id, ct);
            var approval = await db.Approvals.SingleOrDefaultAsync(row => row.Id == id, ct);
            if (approval is null) return await CommitAndReturnAsync(transaction, ApiProblemDetails.NotFound(), ct);

            var check = await CheckDecisionAsync(context, tenantContext, db, audit, jobQueue, timeProvider, approval, "rejected", ct);
            if (check.Error is not null) return await CommitAndReturnAsync(transaction, check.Error, ct);

            var now = timeProvider.GetUtcNow();
            var note = NormalizeNote(request.Note);
            approval.Status = "Rejected";
            approval.DecidedByUserId = check.UserId;
            approval.DecidedAt = now;
            approval.DecisionNote = note;
            WriteAudit(audit, check.ActorId, "approval.rejected", approval, check.ExecutionId, check.CorrelationId,
                new { approvalId = approval.Id, tool = approval.ToolName, decision = "Rejected", notePresent = true, noteLength = note?.Length ?? 0 });
            await db.SaveChangesAsync(ct);
            await jobQueue.EnqueueAsync(check.TenantId, ResumeExecutionJobType, ResumeJobPayload(check.ExecutionId), check.CorrelationId,
                cancellationToken: ct);
            return await CommitAndReturnAsync(transaction, Results.Ok(ToApproval(approval, now)), ct);
        }).RequireAuthorization(AuthorizationPolicies.Approver)
          .Accepts<RejectApprovalRequest>("application/json")
          .Produces<ApprovalResponse>()
          .ProducesProblem(StatusCodes.Status403Forbidden)
          .ProducesProblem(StatusCodes.Status404NotFound)
          .ProducesProblem(StatusCodes.Status409Conflict)
          .AddEndpointFilter<ValidationEndpointFilter<RejectApprovalRequest>>();
    }

    private sealed record DecisionCheck(IResult? Error, Guid TenantId, Guid ExecutionId, Guid UserId, string ActorId, string CorrelationId);

    private static async Task<DecisionCheck> CheckDecisionAsync(HttpContext context, ITenantContext tenantContext, TriagentDbContext db,
        IAuditLog audit, IJobQueue jobQueue, TimeProvider timeProvider, Approval approval, string verb, CancellationToken ct)
    {
        var tenantId = RequireTenant(tenantContext);
        var actorId = GetActorId(context);
        var userId = Guid.TryParse(actorId, out var parsedUserId) && parsedUserId != Guid.Empty
            ? parsedUserId
            : throw new InvalidOperationException("An authenticated user identifier is required to decide an approval.");
        var execution = await db.Executions.SingleOrDefaultAsync(row => row.Id == approval.ExecutionId, ct);
        if (execution is null) return new DecisionCheck(ApiProblemDetails.NotFound(), tenantId, approval.ExecutionId, userId, actorId, GetCorrelationId(context));

        var correlationId = string.IsNullOrWhiteSpace(execution.CorrelationId) ? GetCorrelationId(context) : execution.CorrelationId;
        if (IsTerminal(execution.Status))
        {
            return new DecisionCheck(Conflict($"The execution is no longer active; the approval cannot be {verb}."),
                tenantId, execution.Id, userId, actorId, correlationId);
        }

        if (approval.Status != "Pending")
        {
            return new DecisionCheck(Conflict($"Only a pending approval can be {verb}; the approval is already {approval.Status}."),
                tenantId, execution.Id, userId, actorId, correlationId);
        }

        var now = timeProvider.GetUtcNow();
        if (approval.ExpiresAt <= now)
        {
            approval.Status = "Expired";
            approval.DecidedAt = now;
            WriteAudit(audit, actorId, "approval.expired", approval, execution.Id, correlationId,
                new { approvalId = approval.Id, tool = approval.ToolName, previousStatus = "Pending", trigger = "decision_attempt", requestedAction = verb });
            await db.SaveChangesAsync(ct);
            await jobQueue.EnqueueAsync(tenantId, ResumeExecutionJobType, ResumeJobPayload(execution.Id), correlationId, cancellationToken: ct);
            return new DecisionCheck(Conflict("The approval has expired."), tenantId, execution.Id, userId, actorId, correlationId);
        }

        var settingsDocument = await db.Tenants.AsNoTracking().Where(row => row.Id == tenantId).Select(row => row.Settings)
            .SingleOrDefaultAsync(ct);
        var settings = PolicySettings.FromJson(settingsDocument?.RootElement);
        if (settings.FourEyesRequired && execution.InitiatedByUserId is { } initiator && initiator == userId)
        {
            return new DecisionCheck(Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Forbidden",
                detail: "Four-eyes policy requires a different user to decide this approval."),
                tenantId, execution.Id, userId, actorId, correlationId);
        }

        return new DecisionCheck(null, tenantId, execution.Id, userId, actorId, correlationId);
    }

    private static bool IsTerminal(string status) =>
        status is "Succeeded" or "Failed" or "Abstained" or "Cancelled";

    /// <summary>
    /// Serializes approve/reject decisions for one approval on PostgreSQL so a duplicate or racing submission can
    /// update the row, write the decision audit and enqueue the resume job at most once.
    /// </summary>
    private static async Task<IDbContextTransaction?> BeginApprovalGuardAsync(TriagentDbContext db, Guid approvalId, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return null;
        var transaction = await db.Database.BeginTransactionAsync(ct);
        var lockKey = BitConverter.ToInt64(approvalId.ToByteArray(), 0);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockKey})", ct);
        return transaction;
    }

    private static async Task<IResult> CommitAndReturnAsync(IDbContextTransaction? transaction, IResult result, CancellationToken ct)
    {
        if (transaction is not null) await transaction.CommitAsync(ct);
        return result;
    }

    private static string? NormalizeNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        return note.Trim();
    }

    private static string ResumeJobPayload(Guid executionId) =>
        JsonSerializer.Serialize(new { executionId }, JsonOptions);

    private static string GetCorrelationId(HttpContext context)
    {
        var candidate = context.Response.Headers["X-Correlation-Id"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(candidate)) candidate = context.TraceIdentifier;
        if (string.IsNullOrWhiteSpace(candidate)) return Guid.CreateVersion7().ToString("N");
        return candidate.Length <= 120 ? candidate : candidate[..120];
    }

    private static string GetActorId(HttpContext context)
    {
        var actorId = context.User.FindFirstValue("sub") ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actorId)) throw new InvalidOperationException("An authenticated user identifier is required for approval decisions.");
        return actorId;
    }

    private static void WriteAudit(IAuditLog audit, string actorId, string action, Approval approval, Guid executionId,
        string correlationId, object summary)
    {
        audit.Write(new AuditWriteRequest(AuditActorType.User, actorId, action, "approval", approval.Id.ToString(), correlationId,
            executionId, Summary: JsonSerializer.SerializeToElement(summary, JsonOptions)));
    }

    private static Guid RequireTenant(ITenantContext tenantContext) => tenantContext.TenantId
        ?? throw new InvalidOperationException("An authenticated tenant context is required.");

    private static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: detail);

    private static bool IsExpired(Approval approval, DateTimeOffset now) =>
        approval.Status is "Pending" or "Approved" && approval.ExpiresAt <= now;

    private static ApprovalResponse ToApproval(Approval approval, DateTimeOffset now) => new(approval.Id, approval.ExecutionId,
        approval.StepId, approval.ToolName, approval.ProposedArgs.RootElement.Clone(), approval.ArgsHash, approval.RiskLevel,
        approval.Reason, approval.PolicyRuleIds, approval.Status, approval.RequestedAt, approval.ExpiresAt, IsExpired(approval, now),
        approval.DecidedByUserId, approval.DecidedAt, approval.DecisionNote);

    private static ApprovalDetailResponse ToDetail(Approval approval, Execution execution, Ticket ticket, ExecutionStep? lookupStep,
        DateTimeOffset now)
    {
        JsonElement customer = default, orders = default, subscription = default;
        var customerFound = false;
        string? category = null;
        if (lookupStep is not null && lookupStep.Output.RootElement.ValueKind == JsonValueKind.Object)
        {
            var root = lookupStep.Output.RootElement;
            if (root.TryGetProperty("customerFound", out var found) && found.ValueKind is JsonValueKind.True or JsonValueKind.False)
                customerFound = found.GetBoolean();
            if (root.TryGetProperty("customer", out var customerElement)) customer = customerElement.Clone();
            if (root.TryGetProperty("orders", out var ordersElement)) orders = ordersElement.Clone();
            if (root.TryGetProperty("subscription", out var subscriptionElement)) subscription = subscriptionElement.Clone();
            if (root.TryGetProperty("category", out var categoryElement) && categoryElement.ValueKind == JsonValueKind.String)
                category = categoryElement.GetString();
        }
        var customerContext = JsonSerializer.SerializeToElement(new
        {
            customerFound,
            category,
            customer = customer.ValueKind == JsonValueKind.Undefined ? (JsonElement?)null : customer,
            orders = orders.ValueKind == JsonValueKind.Undefined ? (JsonElement?)null : orders,
            subscription = subscription.ValueKind == JsonValueKind.Undefined ? (JsonElement?)null : subscription
        }, JsonOptions);

        return new ApprovalDetailResponse(approval.Id, approval.ExecutionId, approval.StepId, approval.ToolName,
            approval.ProposedArgs.RootElement.Clone(), approval.ArgsHash, approval.RiskLevel, approval.Reason, approval.PolicyRuleIds,
            approval.Status, approval.RequestedAt, approval.ExpiresAt, IsExpired(approval, now), approval.DecidedByUserId,
            approval.DecidedAt, approval.DecisionNote, execution.Status, execution.Outcome, execution.CorrelationId,
            execution.InitiatedByUserId, ticket.Id, ticket.Subject, ticket.Status, ticket.CustomerEmail, ticket.Category,
            ticket.Priority, customerContext);
    }
}

public sealed record ApproveApprovalRequest(string? Note);
public sealed record RejectApprovalRequest(string? Note);

public sealed class ApproveApprovalRequestValidator : AbstractValidator<ApproveApprovalRequest>
{
    public ApproveApprovalRequestValidator()
    {
        RuleFor(request => request.Note).MaximumLength(2000).When(request => request.Note is not null);
    }
}

public sealed class RejectApprovalRequestValidator : AbstractValidator<RejectApprovalRequest>
{
    public RejectApprovalRequestValidator()
    {
        RuleFor(request => request.Note).Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("A rejection note is required.")
            .MaximumLength(2000);
    }
}

public sealed record ApprovalResponse(Guid Id, Guid ExecutionId, Guid? StepId, string ToolName, JsonElement ProposedArgs,
    string ArgsHash, string RiskLevel, string Reason, string[] PolicyRuleIds, string Status, DateTimeOffset RequestedAt,
    DateTimeOffset ExpiresAt, bool Expired, Guid? DecidedByUserId, DateTimeOffset? DecidedAt, string? DecisionNote);

public sealed record ApprovalDetailResponse(Guid Id, Guid ExecutionId, Guid? StepId, string ToolName, JsonElement ProposedArgs,
    string ArgsHash, string RiskLevel, string Reason, string[] PolicyRuleIds, string Status, DateTimeOffset RequestedAt,
    DateTimeOffset ExpiresAt, bool Expired, Guid? DecidedByUserId, DateTimeOffset? DecidedAt, string? DecisionNote,
    string ExecutionStatus, string ExecutionOutcome, string ExecutionCorrelationId, Guid? InitiatedByUserId,
    Guid TicketId, string TicketSubject, string TicketStatus, string TicketCustomerEmail, string? TicketCategory,
    string? TicketPriority, JsonElement CustomerContext);
