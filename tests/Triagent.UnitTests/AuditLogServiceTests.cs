using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Triagent.Application.Auditing;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class AuditLogServiceTests
{
    [Fact]
    public void Write_stages_an_audit_record_without_accepting_a_tenant_id()
    {
        var tenantContext = new StubTenantContext(Guid.NewGuid());
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql("Host=localhost;Database=triagent;Username=triagent;Password=not-used")
            .Options;
        using var db = new TriagentDbContext(options, tenantContext);
        var auditLog = new AuditLogService(db);
        using var summary = JsonDocument.Parse("{\"field\":\"status\",\"value\":\"Resolved\"}");

        auditLog.Write(new AuditWriteRequest(AuditActorType.User, "user-123", "ticket.resolved", "ticket", "ticket-456", "correlation-789", Summary: summary.RootElement));

        var staged = db.AuditEvents.Local.ShouldHaveSingleItem();
        staged.TenantId.ShouldBe(Guid.Empty);
        staged.ActorType.ShouldBe("User");
        staged.CorrelationId.ShouldBe("correlation-789");
        staged.Summary.RootElement.GetProperty("field").GetString().ShouldBe("status");
    }

    [Fact]
    public void Write_rejects_events_without_a_correlation_id()
    {
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql("Host=localhost;Database=triagent;Username=triagent;Password=not-used")
            .Options;
        using var db = new TriagentDbContext(options, new StubTenantContext(Guid.NewGuid()));
        var auditLog = new AuditLogService(db);

        Should.Throw<ArgumentException>(() => auditLog.Write(new AuditWriteRequest(
            AuditActorType.System, "system", "ticket.created", "ticket", "ticket-1", "")));
    }

    [Fact]
    public void Write_sets_occurred_at_from_the_time_provider()
    {
        var now = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql("Host=localhost;Database=triagent;Username=triagent;Password=not-used")
            .Options;
        using var db = new TriagentDbContext(options, new StubTenantContext(Guid.NewGuid()));
        var auditLog = new AuditLogService(db, new FixedTimeProvider(now));

        auditLog.Write(new AuditWriteRequest(AuditActorType.System, "system", "tool.executed", "tool", "billing.issue_refund", "correlation-1"));

        db.AuditEvents.Local.ShouldHaveSingleItem().OccurredAt.ShouldBe(now);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StubTenantContext(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId => tenantId;
    }
}
