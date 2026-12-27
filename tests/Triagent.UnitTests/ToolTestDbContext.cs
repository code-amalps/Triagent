using System.Text.Json;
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
        modelBuilder.Ignore<JobQueueItem>();
        modelBuilder.Ignore<LlmCall>();
        modelBuilder.Entity<Tenant>().HasKey(row => row.Id);
        modelBuilder.Entity<Tenant>().Property(row => row.Settings).HasConversion(
            doc => doc.RootElement.GetRawText(), json => JsonDocument.Parse(json));
        modelBuilder.Entity<Connector>().HasKey(row => row.Id);
        modelBuilder.Entity<Connector>().HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        modelBuilder.Entity<ToolPolicy>().HasKey(row => row.Id);
        modelBuilder.Entity<ToolPolicy>().HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        modelBuilder.Entity<IdempotencyRecord>(entity =>
        {
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Response).HasConversion(
                doc => doc == null ? null : doc.RootElement.GetRawText(),
                json => json == null ? null : JsonDocument.Parse(json));
            entity.HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        });
    }
}
