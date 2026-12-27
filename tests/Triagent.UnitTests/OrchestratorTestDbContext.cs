using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;

namespace Triagent.UnitTests;

/// <summary>
/// In-memory model for orchestrator tests. Only the entities touched by the execution state machine are mapped;
/// PostgreSQL-only facets (jsonb, tsvector, check constraints) are intentionally omitted because the InMemory
/// provider does not evaluate them.
/// </summary>
internal sealed class OrchestratorTestDbContext : TriagentDbContext
{
    private readonly ITenantContext _tenant;

    public OrchestratorTestDbContext(DbContextOptions<TriagentDbContext> options, ITenantContext tenant)
        : base(options, tenant)
    {
        _tenant = tenant;
    }

    private Guid? CurrentTestTenantId => _tenant.TenantId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Ignore<User>();
        modelBuilder.Ignore<Connector>();
        modelBuilder.Ignore<KbArticle>();
        modelBuilder.Ignore<JobQueueItem>();

        modelBuilder.Entity<Tenant>().HasKey(row => row.Id);
        modelBuilder.Entity<Tenant>().Property(row => row.Settings).HasConversion(doc => doc.RootElement.GetRawText(), json => JsonDocument.Parse(json));
        modelBuilder.Entity<ToolPolicy>(entity =>
        {
            entity.HasKey(row => row.Id);
            entity.HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        });
        modelBuilder.Entity<Agent>(entity =>
        {
            entity.HasKey(row => row.Id);
            entity.HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        });
        modelBuilder.Entity<Ticket>(entity =>
        {
            entity.HasKey(row => row.Id);
            entity.HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        });
        modelBuilder.Entity<Execution>(entity =>
        {
            entity.HasKey(row => row.Id);
            entity.Property(row => row.AgentConfigSnapshot).HasConversion(doc => doc.RootElement.GetRawText(), json => JsonDocument.Parse(json));
            entity.HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        });
        modelBuilder.Entity<ExecutionStep>(entity =>
        {
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Input).HasConversion(doc => doc.RootElement.GetRawText(), json => JsonDocument.Parse(json));
            entity.Property(row => row.Output).HasConversion(doc => doc.RootElement.GetRawText(), json => JsonDocument.Parse(json));
            entity.HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        });
        modelBuilder.Entity<Approval>(entity =>
        {
            entity.HasKey(row => row.Id);
            entity.Property(row => row.ProposedArgs).HasConversion(doc => doc.RootElement.GetRawText(), json => JsonDocument.Parse(json));
            entity.HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        });
        modelBuilder.Entity<AuditEvent>(entity =>
        {
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Summary).HasConversion(doc => doc.RootElement.GetRawText(), json => JsonDocument.Parse(json));
            entity.HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        });
        modelBuilder.Entity<LlmCall>(entity =>
        {
            entity.HasKey(row => row.Id);
            entity.HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        });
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
