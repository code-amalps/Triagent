using Microsoft.EntityFrameworkCore;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Application.Auditing;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class AuditLogTests
{
    [Fact]
    public async Task Writes_are_tenant_scoped_and_reads_apply_filters_and_pagination()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_audit_test")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var tenantContext = new MutableTenantContext(Guid.NewGuid());
        var interceptor = new TenantSaveChangesInterceptor(tenantContext);
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .AddInterceptors(interceptor)
            .Options;
        await using var db = new TriagentDbContext(options, tenantContext);
        await db.Database.MigrateAsync();

        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id, name, slug, settings) VALUES ({tenantA}, 'Tenant A', 'audit-a', '{{}}'::jsonb), ({tenantB}, 'Tenant B', 'audit-b', '{{}}'::jsonb)");
        var auditLog = new AuditLogService(db);
        tenantContext.TenantId = tenantA;
        auditLog.Write(new AuditWriteRequest(AuditActorType.User, "user-a", "ticket.updated", "ticket", "ticket-a", "corr-a"));
        auditLog.Write(new AuditWriteRequest(AuditActorType.User, "user-a", "ticket.closed", "ticket", "ticket-b", "corr-b"));
        await db.SaveChangesAsync();

        var pageOne = await auditLog.ReadAsync(new AuditEventFilter(Page: 1, PageSize: 1));
        var pageTwo = await auditLog.ReadAsync(new AuditEventFilter(Page: 2, PageSize: 1));
        pageOne.Total.ShouldBe(2);
        pageOne.Items.ShouldHaveSingleItem();
        pageTwo.Items.ShouldHaveSingleItem();
        pageOne.Items[0].Id.ShouldNotBe(pageTwo.Items[0].Id);

        var filtered = await auditLog.ReadAsync(new AuditEventFilter(CorrelationId: "corr-b", Page: 1, PageSize: 1));
        filtered.Total.ShouldBe(1);
        filtered.Items.ShouldContain(item => item.CorrelationId == "corr-b");
        tenantContext.TenantId = tenantB;
        (await auditLog.ReadAsync(new AuditEventFilter())).Total.ShouldBe(0);
    }

    private sealed class MutableTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; set; } = tenantId;
    }
}
