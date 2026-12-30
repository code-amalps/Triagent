using Microsoft.EntityFrameworkCore;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Application.Orchestration;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class ExecutionAuditInvariantPostgresTests
{
    [Fact]
    public async Task Postgres_invariant_flags_only_terminal_executions_missing_audit_or_correlation()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_audit_invariant_test")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var tenantId = Guid.NewGuid();
        var tenantContext = new MutableTenantContext(tenantId);
        var interceptor = new TenantSaveChangesInterceptor(tenantContext);
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .AddInterceptors(interceptor)
            .Options;
        await using var db = new TriagentDbContext(options, tenantContext);
        await db.Database.MigrateAsync();

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tenants (id, name, slug, settings) VALUES ({tenantId}, 'Tenant A', 'audit-invariant-a', '{{}}'::jsonb)");
        var ticket = NewTicket(tenantId);
        var succeeded = NewExecution(tenantId, ticket.Id, ExecutionStatuses.Succeeded, "corr-succeeded", ExecutionOutcomes.Resolved);
        var failed = NewExecution(tenantId, ticket.Id, ExecutionStatuses.Failed, "corr-failed", ExecutionOutcomes.Escalated);
        var abstained = NewExecution(tenantId, ticket.Id, ExecutionStatuses.Abstained, "corr-abstained", ExecutionOutcomes.Abstained);
        var cancelled = NewExecution(tenantId, ticket.Id, ExecutionStatuses.Cancelled, "corr-cancelled", ExecutionOutcomes.None);
        var missingAudit = NewExecution(tenantId, ticket.Id, ExecutionStatuses.Failed, "corr-missing-audit", ExecutionOutcomes.Escalated);
        var mismatch = NewExecution(tenantId, ticket.Id, ExecutionStatuses.Succeeded, "corr-mismatch", ExecutionOutcomes.Resolved);
        var queued = NewExecution(tenantId, ticket.Id, ExecutionStatuses.Queued, "", ExecutionOutcomes.None);
        db.Tickets.Add(ticket);
        db.Executions.AddRange(succeeded, failed, abstained, cancelled, missingAudit, mismatch, queued);
        db.AuditEvents.AddRange(
            NewAudit(tenantId, succeeded.Id, "corr-succeeded"),
            NewAudit(tenantId, failed.Id, "corr-failed"),
            NewAudit(tenantId, abstained.Id, "corr-abstained"),
            NewAudit(tenantId, cancelled.Id, "corr-cancelled"),
            NewAudit(tenantId, mismatch.Id, "corr-other"));
        await db.SaveChangesAsync();

        var violations = await ExecutionAuditInvariant.FindViolationsAsync(db);
        violations.Select(item => (item.ExecutionId, item.Kind)).OrderBy(item => item.ExecutionId).ShouldBe(new[]
        {
            (missingAudit.Id, ExecutionAuditViolationKind.MissingAuditEvent),
            (mismatch.Id, ExecutionAuditViolationKind.CorrelationIdMismatch)
        }.OrderBy(item => item.Item1));

        // Non-terminal executions without correlation ids are out of scope.
        violations.ShouldNotContain(item => item.ExecutionId == queued.Id);

        // The invariant respects the caller's tenant scope and does not report another tenant's rows.
        tenantContext.TenantId = Guid.NewGuid();
        (await ExecutionAuditInvariant.FindViolationsAsync(db)).ShouldBeEmpty();
    }

    private static Ticket NewTicket(Guid tenantId) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        Source = "manual",
        Subject = "Audit invariant ticket",
        Body = "Synthetic body.",
        CustomerEmail = "customer@example.test",
        Status = "New",
        CreatedAt = DateTimeOffset.Parse("2026-12-23T09:00:00Z"),
        UpdatedAt = DateTimeOffset.Parse("2026-12-23T09:00:00Z")
    };

    private static Execution NewExecution(Guid tenantId, Guid ticketId, string status, string correlationId, string outcome) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        TicketId = ticketId,
        AgentConfigSnapshot = System.Text.Json.JsonDocument.Parse("{}"),
        Status = status,
        Outcome = outcome,
        CorrelationId = correlationId,
        CreatedAt = DateTimeOffset.Parse("2026-12-23T09:00:00Z"),
        CompletedAt = ExecutionAuditInvariant.TerminalStatuses.Contains(status)
            ? DateTimeOffset.Parse("2026-12-23T09:05:00Z")
            : null
    };

    private static AuditEvent NewAudit(Guid tenantId, Guid executionId, string correlationId) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        OccurredAt = DateTimeOffset.Parse("2026-12-23T09:05:00Z"),
        ActorType = "System",
        ActorId = "orchestrator",
        Action = "execution.finished",
        EntityType = "execution",
        EntityId = executionId.ToString(),
        CorrelationId = correlationId,
        ExecutionId = executionId,
        Summary = System.Text.Json.JsonDocument.Parse("{}")
    };

    private sealed class MutableTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; set; } = tenantId;
    }
}
