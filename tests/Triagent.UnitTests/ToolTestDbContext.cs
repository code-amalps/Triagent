using Microsoft.EntityFrameworkCore;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;

namespace Triagent.UnitTests;

internal sealed class ToolTestDbContext : TriagentDbContext
{
    private readonly ITenantContext tenant;

    public ToolTestDbContext(DbContextOptions<TriagentDbContext> options, ITenantContext tenant) : base(options, tenant)
    {
        this.tenant = tenant;
    }

    private Guid? CurrentTestTenantId => tenant.TenantId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Ignore<User>();
        modelBuilder.Ignore<Agent>();
        modelBuilder.Ignore<KbArticle>();
        modelBuilder.Ignore<Ticket>();
        modelBuilder.Ignore<Execution>();
        modelBuilder.Ignore<ExecutionStep>();
        modelBuilder.Ignore<Approval>();
        modelBuilder.Ignore<AuditEvent>();
        modelBuilder.Ignore<IdempotencyRecord>();
        modelBuilder.Ignore<JobQueueItem>();
        modelBuilder.Ignore<LlmCall>();
        modelBuilder.Entity<Tenant>().HasKey(row => row.Id);
        modelBuilder.Entity<Tenant>().Ignore(row => row.Settings);
        modelBuilder.Entity<Connector>().HasKey(row => row.Id);
        modelBuilder.Entity<Connector>().HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        modelBuilder.Entity<ToolPolicy>().HasKey(row => row.Id);
        modelBuilder.Entity<ToolPolicy>().HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
    }
}
