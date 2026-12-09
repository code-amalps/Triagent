using Microsoft.EntityFrameworkCore;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class TenantIsolationTests
{
    [Fact]
    public async Task Global_filter_limits_queries_to_the_active_tenant()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_tenant_test")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var tenantContext = new MutableTenantContext(Guid.NewGuid());
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .Options;
        await using var db = new TriagentDbContext(options, tenantContext);
        await db.Database.MigrateAsync();

        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id, name, slug, settings) VALUES ({tenantA}, 'A', 'tenant-a', '{{}}'::jsonb), ({tenantB}, 'B', 'tenant-b', '{{}}'::jsonb)");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tickets (id, tenant_id, source, subject, body, customer_email, status) VALUES ({Guid.NewGuid()}, {tenantA}, 'manual', 'A ticket', '', 'a@example.test', 'New'), ({Guid.NewGuid()}, {tenantB}, 'manual', 'B ticket', '', 'b@example.test', 'New')");

        tenantContext.TenantId = tenantB;
        (await db.Tickets.Select(ticket => ticket.Subject).SingleAsync()).ShouldBe("B ticket");
        tenantContext.TenantId = tenantA;
        (await db.Tickets.Select(ticket => ticket.Subject).SingleAsync()).ShouldBe("A ticket");
        tenantContext.TenantId = null;
        (await db.Tickets.CountAsync()).ShouldBe(0);
    }

    private sealed class MutableTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; set; } = tenantId;
    }
}
