using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ExecutionAuditInvariantTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-3333-4333-8333-333333333333");

    [Fact]
    public async Task Reports_missing_audit_missing_correlation_and_mismatch_only_for_terminal_executions()
    {
        var tenantContext = new MutableTestTenantContext(TenantId);
        await using var db = NewDb(tenantContext);
        var ticket = NewTicket();
        db.Tickets.Add(ticket);

        var validSucceeded = NewExecution(ticket.Id, ExecutionStatuses.Succeeded, "corr-valid", ExecutionOutcomes.Resolved);
        var validFailed = NewExecution(ticket.Id, ExecutionStatuses.Failed, "corr-failed-ok", ExecutionOutcomes.Escalated);
        var missingAudit = NewExecution(ticket.Id, ExecutionStatuses.Failed, "corr-missing-audit", ExecutionOutcomes.Escalated);
        var mismatch = NewExecution(ticket.Id, ExecutionStatuses.Abstained, "corr-mismatch", ExecutionOutcomes.Abstained);
        var missingCorrelation = NewExecution(ticket.Id, ExecutionStatuses.Cancelled, "", ExecutionOutcomes.None);
        var queued = NewExecution(ticket.Id, ExecutionStatuses.Queued, "corr-queued", ExecutionOutcomes.None);
        var running = NewExecution(ticket.Id, ExecutionStatuses.Running, "", ExecutionOutcomes.None);
        var awaitingApproval = NewExecution(ticket.Id, ExecutionStatuses.AwaitingApproval, "corr-awaiting", ExecutionOutcomes.None);
        db.Executions.AddRange(validSucceeded, validFailed, missingAudit, mismatch, missingCorrelation, queued, running, awaitingApproval);
        db.AuditEvents.AddRange(
            NewAudit(validSucceeded.Id, "corr-valid"),
            NewAudit(validSucceeded.Id, "corr-unrelated-extra"),
            NewAudit(validFailed.Id, "corr-failed-ok"),
            NewAudit(mismatch.Id, "corr-wrong"),
            NewAudit(missingCorrelation.Id, "corr-cancelled"));
        await db.SaveChangesAsync();

        var violations = await ExecutionAuditInvariant.FindViolationsAsync(db);

        violations.Select(violation => (violation.ExecutionId, violation.Status, violation.Kind))
            .OrderBy(item => item.ExecutionId)
            .ShouldBe(new[]
            {
                (missingAudit.Id, ExecutionStatuses.Failed, ExecutionAuditViolationKind.MissingAuditEvent),
                (mismatch.Id, ExecutionStatuses.Abstained, ExecutionAuditViolationKind.CorrelationIdMismatch),
                (missingCorrelation.Id, ExecutionStatuses.Cancelled, ExecutionAuditViolationKind.MissingCorrelationId)
            }.OrderBy(item => item.Item1));
        violations.Single(violation => violation.ExecutionId == missingAudit.Id).AuditEventCount.ShouldBe(0);
        violations.Single(violation => violation.ExecutionId == mismatch.Id).AuditEventCount.ShouldBe(1);
        violations.Single(violation => violation.ExecutionId == missingCorrelation.Id).CorrelationId.ShouldBe("");
    }

    [Fact]
    public async Task Passes_when_every_terminal_status_has_a_matching_correlated_audit_event()
    {
        var tenantContext = new MutableTestTenantContext(TenantId);
        await using var db = NewDb(tenantContext);
        var ticket = NewTicket();
        db.Tickets.Add(ticket);
        var executions = new[]
        {
            NewExecution(ticket.Id, ExecutionStatuses.Succeeded, "corr-succeeded", ExecutionOutcomes.Resolved),
            NewExecution(ticket.Id, ExecutionStatuses.Failed, "corr-failed", ExecutionOutcomes.Escalated),
            NewExecution(ticket.Id, ExecutionStatuses.Abstained, "corr-abstained", ExecutionOutcomes.Abstained),
            NewExecution(ticket.Id, ExecutionStatuses.Cancelled, "corr-cancelled", ExecutionOutcomes.None)
        };
        db.Executions.AddRange(executions);
        foreach (var execution in executions)
            db.AuditEvents.Add(NewAudit(execution.Id, execution.CorrelationId));
        db.Executions.Add(NewExecution(ticket.Id, ExecutionStatuses.Queued, "", ExecutionOutcomes.None));
        await db.SaveChangesAsync();

        (await ExecutionAuditInvariant.FindViolationsAsync(db)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Failed_and_abstained_orchestrator_paths_satisfy_the_invariant()
    {
        await using (var harness = new OrchestratorHarness())
        {
            harness.ScriptedLlm.Enqueue(LlmTestHelpers.InvalidClassificationJson, 100, 40, "scripted-mock");
            harness.ScriptedLlm.Enqueue(LlmTestHelpers.InvalidClassificationJson, 110, 45, "scripted-mock");
            var failed = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-invariant-failed");
            failed.Status.ShouldBe(ExecutionStatuses.Failed);
            (await ExecutionAuditInvariant.FindViolationsAsync(harness.Db)).ShouldBeEmpty();
        }

        await using (var harness = new OrchestratorHarness())
        {
            harness.ScriptedLlm.Enqueue(
                OrchestratorHarness.ClassificationJson("order_status", 0.59, "Uncertain order question."), 100, 40, "scripted-mock");
            var abstained = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-invariant-abstained");
            abstained.Status.ShouldBe(ExecutionStatuses.Abstained);
            (await ExecutionAuditInvariant.FindViolationsAsync(harness.Db)).ShouldBeEmpty();
        }
    }

    private static OrchestratorTestDbContext NewDb(MutableTestTenantContext tenantContext)
    {
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseInMemoryDatabase("audit-invariant-" + Guid.NewGuid().ToString("N"))
            .AddInterceptors(new TenantSaveChangesInterceptor(tenantContext))
            .Options;
        return new OrchestratorTestDbContext(options, tenantContext);
    }

    private static Ticket NewTicket() => new()
    {
        Id = Guid.NewGuid(),
        TenantId = TenantId,
        Source = "manual",
        Subject = "Audit invariant ticket",
        Body = "Synthetic body.",
        CustomerEmail = "customer@example.test",
        Status = "New",
        CreatedAt = DateTimeOffset.Parse("2026-12-23T09:00:00Z"),
        UpdatedAt = DateTimeOffset.Parse("2026-12-23T09:00:00Z")
    };

    private static Execution NewExecution(Guid ticketId, string status, string correlationId, string outcome) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = TenantId,
        TicketId = ticketId,
        AgentConfigSnapshot = JsonDocument.Parse("{}"),
        Status = status,
        Outcome = outcome,
        CorrelationId = correlationId,
        CreatedAt = DateTimeOffset.Parse("2026-12-23T09:00:00Z"),
        CompletedAt = ExecutionAuditInvariant.TerminalStatuses.Contains(status)
            ? DateTimeOffset.Parse("2026-12-23T09:05:00Z")
            : null
    };

    private static AuditEvent NewAudit(Guid executionId, string correlationId) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = TenantId,
        OccurredAt = DateTimeOffset.Parse("2026-12-23T09:05:00Z"),
        ActorType = "System",
        ActorId = "orchestrator",
        Action = "execution.finished",
        EntityType = "execution",
        EntityId = executionId.ToString(),
        CorrelationId = correlationId,
        ExecutionId = executionId,
        Summary = JsonDocument.Parse("{}")
    };
}
