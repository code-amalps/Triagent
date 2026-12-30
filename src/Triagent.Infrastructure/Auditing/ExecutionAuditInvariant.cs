using Microsoft.EntityFrameworkCore;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Auditing;

public enum ExecutionAuditViolationKind
{
    MissingCorrelationId,
    MissingAuditEvent,
    CorrelationIdMismatch
}

public sealed record ExecutionAuditViolation(
    Guid ExecutionId,
    string Status,
    string? CorrelationId,
    int AuditEventCount,
    ExecutionAuditViolationKind Kind);

/// <summary>
/// M4-S10 / G6 invariant: every execution that reached a terminal status has a non-empty
/// correlation id and at least one linked audit event carrying that same correlation id.
/// Reused by the demo/eval pass and intended for the M6 eval harness. Runs under the
/// caller's tenant scope, matching the rest of the audited data access.
/// </summary>
public static class ExecutionAuditInvariant
{
    public static readonly string[] TerminalStatuses =
    [
        ExecutionStatuses.Succeeded,
        ExecutionStatuses.Failed,
        ExecutionStatuses.Abstained,
        ExecutionStatuses.Cancelled
    ];

    public static async Task<IReadOnlyList<ExecutionAuditViolation>> FindViolationsAsync(
        TriagentDbContext db,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var terminal = await db.Executions.AsNoTracking()
            .Where(execution => TerminalStatuses.Contains(execution.Status))
            .Select(execution => new { execution.Id, execution.Status, execution.CorrelationId })
            .OrderBy(execution => execution.Id)
            .ToListAsync(cancellationToken);
        if (terminal.Count == 0) return [];

        var executionIds = terminal.Select(execution => execution.Id).ToList();
        var audits = await db.AuditEvents.AsNoTracking()
            .Where(audit => audit.ExecutionId != null && executionIds.Contains(audit.ExecutionId.Value))
            .Select(audit => new { audit.ExecutionId, audit.CorrelationId })
            .ToListAsync(cancellationToken);
        var correlationsByExecution = audits
            .GroupBy(audit => audit.ExecutionId!.Value)
            .ToDictionary(group => group.Key, group => group.Select(audit => audit.CorrelationId).ToList());

        var violations = new List<ExecutionAuditViolation>();
        foreach (var execution in terminal)
        {
            correlationsByExecution.TryGetValue(execution.Id, out var correlations);
            var auditCount = correlations?.Count ?? 0;
            ExecutionAuditViolationKind? kind = null;
            if (string.IsNullOrWhiteSpace(execution.CorrelationId))
                kind = ExecutionAuditViolationKind.MissingCorrelationId;
            else if (auditCount == 0)
                kind = ExecutionAuditViolationKind.MissingAuditEvent;
            else if (!correlations!.Any(correlation => string.Equals(correlation, execution.CorrelationId, StringComparison.Ordinal)))
                kind = ExecutionAuditViolationKind.CorrelationIdMismatch;

            if (kind is { } violationKind)
                violations.Add(new ExecutionAuditViolation(execution.Id, execution.Status, execution.CorrelationId, auditCount, violationKind));
        }

        return violations;
    }
}
