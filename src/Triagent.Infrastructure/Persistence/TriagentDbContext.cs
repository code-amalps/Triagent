using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using NpgsqlTypes;
using Triagent.Application.Tenancy;

namespace Triagent.Infrastructure.Persistence;

public class TriagentDbContext(DbContextOptions<TriagentDbContext> options, ITenantContext? tenantContext = null) : DbContext(options)
{
    private Guid? CurrentTenantId => tenantContext?.TenantId;
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Connector> Connectors => Set<Connector>();
    public DbSet<ToolPolicy> ToolPolicies => Set<ToolPolicy>();
    public DbSet<Agent> Agents => Set<Agent>();
    public DbSet<KbArticle> KbArticles => Set<KbArticle>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<Execution> Executions => Set<Execution>();
    public DbSet<ExecutionStep> ExecutionSteps => Set<ExecutionStep>();
    public DbSet<Approval> Approvals => Set<Approval>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<JobQueueItem> JobQueue => Set<JobQueueItem>();
    public DbSet<LlmCall> LlmCalls => Set<LlmCall>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Tenant>(e => { e.ToTable("tenants"); e.HasKey(x => x.Id); e.HasIndex(x => x.Slug).IsUnique(); e.Property(x => x.Settings).HasColumnType("jsonb").HasDefaultValueSql("'{\"auto_run_on_intake\":false,\"auto_send_replies\":false,\"auto_send_categories\":[],\"classify_confidence_min\":0.6,\"auto_send_confidence_min\":0.85,\"four_eyes_required\":true,\"approval_ttl_hours\":24,\"refund_max_amount\":200,\"credit_max_amount\":50,\"refund_velocity_max_24h\":3}'::jsonb"); e.Property(x => x.CreatedAt).HasDefaultValueSql("now()"); });
        TenantTable<User>(modelBuilder, "users");
        TenantTable<Connector>(modelBuilder, "connectors");
        TenantTable<ToolPolicy>(modelBuilder, "tool_policies");
        TenantTable<Agent>(modelBuilder, "agents");
        TenantTable<KbArticle>(modelBuilder, "kb_articles");
        TenantTable<Ticket>(modelBuilder, "tickets");
        TenantTable<Execution>(modelBuilder, "executions");
        TenantTable<ExecutionStep>(modelBuilder, "execution_steps");
        TenantTable<Approval>(modelBuilder, "approvals");
        TenantTable<AuditEvent>(modelBuilder, "audit_events");
        TenantTable<IdempotencyRecord>(modelBuilder, "idempotency_records");
        TenantTable<JobQueueItem>(modelBuilder, "job_queue");
        TenantTable<LlmCall>(modelBuilder, "llm_calls");

        modelBuilder.Entity<User>(e => { e.HasIndex(x => new { x.TenantId, x.Email }).IsUnique(); e.ToTable(t => t.HasCheckConstraint("ck_users_role", "role IN ('Admin','Operator','Approver','Viewer')")); });
        modelBuilder.Entity<Connector>(e => { e.HasIndex(x => new { x.TenantId, x.Kind }).IsUnique(); e.Property(x => x.EncryptedCredentials).HasColumnType("bytea"); e.ToTable(t => { t.HasCheckConstraint("ck_connectors_kind", "kind IN ('helpdesk','crm','billing','email')"); t.HasCheckConstraint("ck_connectors_auth_type", "auth_type IN ('none','api_key','oauth_client_credentials')"); }); });
        modelBuilder.Entity<ToolPolicy>(e => e.HasIndex(x => new { x.TenantId, x.ToolName }).IsUnique());
        modelBuilder.Entity<Agent>(e => { e.Property(x => x.AllowedTools).HasColumnType("text[]"); e.Property(x => x.Temperature).HasPrecision(4, 3); });
        modelBuilder.Entity<KbArticle>(e => { e.Property<NpgsqlTsVector>("SearchVector").HasColumnType("tsvector").HasComputedColumnSql("setweight(to_tsvector('english'::regconfig, coalesce(title, '')), 'A') || setweight(array_to_tsvector(tags), 'B') || setweight(to_tsvector('english'::regconfig, coalesce(body, '')), 'C')", stored: true); e.HasIndex("SearchVector").HasMethod("gin"); });
        modelBuilder.Entity<Ticket>(e => { e.HasIndex(x => new { x.TenantId, x.ExternalId }).IsUnique().HasFilter("external_id IS NOT NULL"); e.ToTable(t => { t.HasCheckConstraint("ck_tickets_source", "source IN ('webhook','manual','import')"); t.HasCheckConstraint("ck_tickets_status", "status IN ('New','Triaging','AwaitingApproval','Resolved','Escalated','Failed')"); }); });
        modelBuilder.Entity<Execution>(e => { e.Property(x => x.AgentConfigSnapshot).HasColumnType("jsonb"); e.Property(x => x.CostUsd).HasPrecision(12, 6); e.HasIndex(x => new { x.TenantId, x.Status, x.CreatedAt }).IsDescending(false, false, true); e.HasIndex(x => new { x.TenantId, x.CorrelationId }); e.ToTable(t => { t.HasCheckConstraint("ck_executions_status", "status IN ('Queued','Running','AwaitingApproval','Succeeded','Failed','Abstained','Cancelled')"); t.HasCheckConstraint("ck_executions_outcome", "outcome IN ('None','Resolved','Escalated','Abstained')"); }); });
        modelBuilder.Entity<ExecutionStep>(e => { e.Property(x => x.Input).HasColumnType("jsonb"); e.Property(x => x.Output).HasColumnType("jsonb"); e.HasIndex(x => new { x.ExecutionId, x.Seq }).IsUnique(); e.ToTable(t => { t.HasCheckConstraint("ck_execution_steps_kind", "kind IN ('Classify','Retrieve','Lookup','Plan','PolicyCheck','ApprovalWait','ToolCall','Compose','Reply','Finalize')"); t.HasCheckConstraint("ck_execution_steps_status", "status IN ('Pending','Running','Succeeded','Failed','Skipped')"); }); });
        modelBuilder.Entity<Approval>(e => { e.Property(x => x.ProposedArgs).HasColumnType("jsonb"); e.Property(x => x.PolicyRuleIds).HasColumnType("text[]"); e.ToTable(t => { t.HasCheckConstraint("ck_approvals_status", "status IN ('Pending','Approved','Rejected','Expired','Superseded')"); }); });
        modelBuilder.Entity<AuditEvent>(e => { e.Property(x => x.Summary).HasColumnType("jsonb"); e.HasIndex(x => new { x.TenantId, x.OccurredAt }).IsDescending(false, true); e.HasIndex(x => new { x.TenantId, x.CorrelationId }); e.ToTable(t => t.HasCheckConstraint("ck_audit_events_actor_type", "actor_type IN ('User','Agent','System')")); });
        modelBuilder.Entity<IdempotencyRecord>(e => { e.Property(x => x.Response).HasColumnType("jsonb"); e.HasIndex(x => new { x.TenantId, x.Key }).IsUnique(); e.ToTable(t => t.HasCheckConstraint("ck_idempotency_records_status", "status IN ('InProgress','Succeeded','Failed')")); });
        modelBuilder.Entity<JobQueueItem>(e => { e.Property(x => x.Payload).HasColumnType("jsonb"); e.Property(x => x.ReplayCount).HasDefaultValue(0); e.Property(x => x.MaxReplays).HasDefaultValue(3); e.HasIndex(x => new { x.Status, x.RunAfter }); e.HasIndex(x => new { x.TenantId, x.Status, x.CreatedAt }).IsDescending(false, false, true); e.HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId).OnDelete(DeleteBehavior.SetNull); e.ToTable(t => { t.HasCheckConstraint("ck_job_queue_type", "type IN ('RunExecution','ResumeExecution','ExpireApprovals','Other')"); t.HasCheckConstraint("ck_job_queue_status", "status IN ('Queued','Running','Succeeded','Failed','DeadLetter')"); t.HasCheckConstraint("ck_job_queue_replay_count", "replay_count >= 0 AND replay_count <= max_replays"); t.HasCheckConstraint("ck_job_queue_max_replays", "max_replays BETWEEN 1 AND 20"); }); });
        modelBuilder.Entity<LlmCall>(e => { e.Property(x => x.CostUsd).HasPrecision(12, 6); e.ToTable(t => { t.HasCheckConstraint("ck_llm_calls_purpose", "purpose IN ('classify','plan','compose','eval')"); t.HasCheckConstraint("ck_llm_calls_status", "status IN ('Ok','InvalidOutput','Error')"); }); });

        modelBuilder.Entity<Execution>().HasOne<Ticket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Execution>().HasOne<Agent>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<Execution>().HasOne<User>().WithMany().HasForeignKey(x => x.InitiatedByUserId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<ExecutionStep>().HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Approval>().HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Approval>().HasOne<ExecutionStep>().WithMany().HasForeignKey(x => x.StepId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<Approval>().HasOne<User>().WithMany().HasForeignKey(x => x.DecidedByUserId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<LlmCall>().HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<LlmCall>().HasOne<ExecutionStep>().WithMany().HasForeignKey(x => x.StepId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<AuditEvent>().HasOne<Execution>().WithMany().HasForeignKey(x => x.ExecutionId).OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Tenant>().Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        ApplySnakeCase(modelBuilder.Model);
    }

    private void TenantTable<TEntity>(ModelBuilder modelBuilder, string table) where TEntity : class
    {
        var entity = modelBuilder.Entity<TEntity>();
        entity.ToTable(table);
        entity.HasKey("Id");
        entity.HasOne<Tenant>().WithMany().HasForeignKey("TenantId").OnDelete(DeleteBehavior.Cascade);
        entity.HasIndex("TenantId");
        entity.HasQueryFilter(row => EF.Property<Guid>(row, "TenantId") == CurrentTenantId);
        foreach (var property in entity.Metadata.GetProperties().Where(p => p.ClrType == typeof(DateTimeOffset) && p.Name is ("CreatedAt" or "UpdatedAt" or "OccurredAt" or "RequestedAt" or "RunAfter")))
            property.SetDefaultValueSql("now()");
    }

    private static void ApplySnakeCase(IMutableModel model)
    {
        foreach (var entity in model.GetEntityTypes())
        {
            if (entity.GetTableName() is { } table) entity.SetTableName(ToSnakeCase(table));
            foreach (var property in entity.GetProperties()) property.SetColumnName(ToSnakeCase(property.Name));
            foreach (var key in entity.GetKeys()) key.SetName(ToSnakeCase(key.GetName()!));
            foreach (var index in entity.GetIndexes()) index.SetDatabaseName(ToSnakeCase(index.GetDatabaseName()!));
            foreach (var fk in entity.GetForeignKeys()) fk.SetConstraintName(ToSnakeCase(fk.GetConstraintName()!));
        }
    }

    private static string ToSnakeCase(string value) => string.Concat(value.Select((character, index) => index > 0 && char.IsUpper(character) ? "_" + char.ToLowerInvariant(character) : char.ToLowerInvariant(character).ToString()));
}
