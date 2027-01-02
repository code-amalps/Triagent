using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Triagent.Api.Authorization;
using Triagent.Api.Errors;
using Triagent.Api.Pagination;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Jobs;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Api.Resources;

/// <summary>
/// Admin-only dead-letter inspection and replay endpoints (FR-071). Every replay is audited with the original
/// job correlation id, previous attempt details and execution link so it can be traced back to the failed attempt.
/// </summary>
public static class AdminJobEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapAdminJobEndpoints(this WebApplication app)
    {
        app.MapGet("/admin/jobs", async ([FromQuery] string? status, [AsParameters] PageRequest page, ITenantContext tenantContext,
            IJobQueue jobQueue, CancellationToken ct) =>
        {
            var normalizedStatus = string.IsNullOrWhiteSpace(status) ? null : status.Trim();
            if (normalizedStatus is not null && !JobQueueStatuses.All.Contains(normalizedStatus, StringComparer.Ordinal))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["status"] = ["Status must be one of Queued, Running, Succeeded, Failed, or DeadLetter."]
                });
            }

            var tenantId = RequireTenant(tenantContext);
            var result = await jobQueue.ListAsync(tenantId, normalizedStatus, page.Page, page.PageSize, ct);
            return Results.Ok(new PageResult<AdminJobResponse>(result.Items.Select(ToJob).ToArray(), result.Total, result.Page, result.PageSize));
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .Produces<PageResult<AdminJobResponse>>()
          .ProducesValidationProblem()
          .AddEndpointFilter<ValidationEndpointFilter<PageRequest>>();

        app.MapPost("/admin/jobs/{id:guid}/replay", async (Guid id, HttpContext context, ITenantContext tenantContext,
            TriagentDbContext db, IJobQueue jobQueue, IAuditLog audit, CancellationToken ct) =>
        {
            var tenantId = RequireTenant(tenantContext);
            var actorId = context.User.FindFirstValue("sub") ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actorId)) throw new InvalidOperationException("An authenticated user identifier is required for audit writes.");

            await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
            var result = await jobQueue.ReplayAsync(tenantId, id, ct);
            switch (result.Outcome)
            {
                case JobReplayOutcome.NotFound:
                    return ApiProblemDetails.NotFound();
                case JobReplayOutcome.InvalidState:
                    return Conflict("Only DeadLetter or Failed jobs can be replayed.");
                case JobReplayOutcome.ReplayLimitReached:
                    return Conflict("The job has reached its maximum number of replays.");
            }

            var job = result.Job!;
            // Link the audit row to the original execution even when the job was dead-lettered before the worker
            // had a chance to attach its execution id; the original correlation id is always preserved.
            var executionId = job.ExecutionId ?? await db.Executions.AsNoTracking()
                .Where(row => row.CorrelationId == job.CorrelationId)
                .OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
                .Select(row => (Guid?)row.Id)
                .FirstOrDefaultAsync(ct);
            audit.Write(new AuditWriteRequest(AuditActorType.User, actorId, "job.replayed", "job", job.Id.ToString(),
                job.CorrelationId, executionId, Summary: JsonSerializer.SerializeToElement(new
                {
                    jobId = job.Id,
                    jobType = job.Type,
                    previousStatus = result.PreviousStatus,
                    previousAttempts = result.PreviousAttempts,
                    previousReplayCount = result.PreviousReplayCount,
                    replayCount = job.ReplayCount,
                    maxReplays = job.MaxReplays,
                    previousLastError = result.PreviousLastError,
                    previousDeadLetteredAt = result.PreviousDeadLetteredAt,
                    lastReplayAt = job.LastReplayAt,
                    executionId,
                    originalCorrelationId = job.CorrelationId,
                    previousExecutionId = job.ExecutionId
                }, JsonOptions)));
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return Results.Ok(ToJob(job));
        }).RequireAuthorization(AuthorizationPolicies.Admin)
          .Produces<AdminJobResponse>()
          .ProducesProblem(StatusCodes.Status404NotFound)
          .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static Guid RequireTenant(ITenantContext tenantContext) => tenantContext.TenantId
        ?? throw new InvalidOperationException("An authenticated tenant context is required.");

    private static IResult Conflict(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: detail);

    private static AdminJobResponse ToJob(JobRecord job) => new(job.Id, job.Type, job.Status, job.ExecutionId, job.CorrelationId,
        job.Attempts, job.MaxAttempts, job.ReplayCount, job.MaxReplays, job.RunAfter, job.CreatedAt, job.CompletedAt,
        job.DeadLetteredAt, job.LastReplayAt, job.LockedUntil, job.LastError);
}

public sealed record AdminJobResponse(Guid Id, string Type, string Status, Guid? ExecutionId, string CorrelationId,
    int Attempts, int MaxAttempts, int ReplayCount, int MaxReplays, DateTimeOffset RunAfter, DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt, DateTimeOffset? DeadLetteredAt, DateTimeOffset? LastReplayAt, DateTimeOffset? LockedUntil,
    string? LastError);
