using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Triagent.Application.Auditing;
using Triagent.Application.Jobs;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Worker;

/// <summary>
/// Worker handler for ExpireApprovals jobs. Marks tenant-scoped pending approvals whose expiry has passed as Expired,
/// writes an approval.expired audit event, and enqueues ResumeExecution for each still-active execution so the
/// orchestrator can escalate through its normal approval-expired path.
/// </summary>
public sealed class ExpireApprovalsJobHandler(TriagentDbContext db, ITenantContext tenantContext, IJobQueue jobQueue, IAuditLog audit,
    TimeProvider timeProvider, ILogger<ExpireApprovalsJobHandler> logger) : IJobHandler
{
    public const string Type = "ExpireApprovals";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string JobType => Type;

    public async Task HandleAsync(JobLease job, CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId
            ?? throw new InvalidOperationException("ExpireApprovals requires a tenant-scoped context.");
        if (job.TenantId != tenantId)
            throw new InvalidOperationException("ExpireApprovals job tenant does not match the current tenant scope.");

        var now = timeProvider.GetUtcNow();
        var expired = await db.Approvals.Where(approval => approval.Status == "Pending" && approval.ExpiresAt <= now)
            .OrderBy(approval => approval.ExpiresAt).ThenBy(approval => approval.Id).ToListAsync(cancellationToken);
        if (expired.Count == 0)
        {
            logger.LogInformation("ExpireApprovals job {JobId} found no expired pending approvals for tenant {TenantId}.", job.Id, tenantId);
            return;
        }

        var executionIds = expired.Select(approval => approval.ExecutionId).Distinct().ToList();
        var executions = await db.Executions.Where(execution => executionIds.Contains(execution.Id))
            .ToDictionaryAsync(execution => execution.Id, cancellationToken);
        var resumable = new List<Guid>();
        foreach (var approval in expired)
        {
            if (!executions.TryGetValue(approval.ExecutionId, out var execution)) continue;
            approval.Status = "Expired";
            approval.DecidedAt ??= now;
            audit.Write(new AuditWriteRequest(AuditActorType.System, "approval-expiry", "approval.expired", "approval", approval.Id.ToString(),
                execution.CorrelationId, execution.Id, Reason: "The approval expired before a decision was made.",
                Summary: JsonSerializer.SerializeToElement(new
                {
                    approvalId = approval.Id, tool = approval.ToolName, previousStatus = "Pending", expiresAt = approval.ExpiresAt, trigger = "expiry_job"
                }, JsonOptions)));
            if (!IsTerminal(execution.Status) && !resumable.Contains(execution.Id)) resumable.Add(execution.Id);
        }
        await db.SaveChangesAsync(cancellationToken);

        foreach (var executionId in resumable)
        {
            var correlationId = executions[executionId].CorrelationId;
            if (string.IsNullOrWhiteSpace(correlationId)) correlationId = job.CorrelationId;
            if (string.IsNullOrWhiteSpace(correlationId)) correlationId = $"approval-expiry-{executionId:N}";
            if (correlationId.Length > 120) correlationId = correlationId[..120];
            await jobQueue.EnqueueAsync(tenantId, RunExecutionJobHandler.ResumeType,
                JsonSerializer.Serialize(new { executionId }, JsonOptions), correlationId, cancellationToken: cancellationToken);
        }

        logger.LogInformation("ExpireApprovals job {JobId} expired {Count} approval(s) and enqueued {ResumeCount} resume job(s) for tenant {TenantId}.",
            job.Id, expired.Count, resumable.Count, tenantId);
    }

    private static bool IsTerminal(string status) => status is "Succeeded" or "Failed" or "Abstained" or "Cancelled";
}
