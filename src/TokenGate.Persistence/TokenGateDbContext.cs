using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TokenGate.Core.Metering;
using TokenGate.Persistence.Entities;

namespace TokenGate.Persistence;

/// <summary>EF Core context for keys, effective-dated prices and metered requests.</summary>
public sealed class TokenGateDbContext : DbContext
{
    private const decimal CostScale = 100_000_000m;
    private const decimal PriceScale = 1_000_000m;

    public TokenGateDbContext(DbContextOptions<TokenGateDbContext> options)
        : base(options)
    {
    }

    public DbSet<Tenant> Tenants => Set<Tenant>();

    public DbSet<Team> Teams => Set<Team>();

    public DbSet<ApiKeyEntity> ApiKeys => Set<ApiKeyEntity>();

    public DbSet<PriceEntity> Prices => Set<PriceEntity>();

    public DbSet<ConfigVersion> ConfigVersions => Set<ConfigVersion>();

    public DbSet<BudgetEntity> Budgets => Set<BudgetEntity>();

    public DbSet<AlertEntity> Alerts => Set<AlertEntity>();

    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();

    public DbSet<RequestRecord> Requests => Set<RequestRecord>();

    public DbSet<RequestPayloadEntity> RequestPayloads => Set<RequestPayloadEntity>();

    public DbSet<FeedbackEntity> Feedback => Set<FeedbackEntity>();

    public DbSet<EvalResultEntity> EvalResults => Set<EvalResultEntity>();

    public DbSet<EvalRunEntity> EvalRuns => Set<EvalRunEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Tenant>(entity =>
        {
            entity.ToTable("Tenants");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(26);
            entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
        });

        modelBuilder.Entity<Team>(entity =>
        {
            entity.ToTable("Teams");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(26);
            entity.Property(x => x.TenantId).HasMaxLength(26).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
            entity.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ApiKeyEntity>(entity =>
        {
            entity.ToTable("ApiKeys");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(26);
            entity.Property(x => x.TenantId).HasMaxLength(26).IsRequired();
            entity.Property(x => x.TeamId).HasMaxLength(26);
            entity.Property(x => x.DefaultApp).HasMaxLength(100);
            entity.Property(x => x.KeyPrefix).HasMaxLength(16).IsRequired();
            entity.Property(x => x.KeyHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(x => x.KeyHash).IsUnique();
            entity.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
            // SQL Server rejects the second cascade path Tenant -> Team -> ApiKey. The API refuses
            // to delete a team while keys still reference it, so NO ACTION is the correct rule.
            entity.HasOne<Team>().WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<PriceEntity>(entity =>
        {
            entity.ToTable("Pricing");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Deployment).HasMaxLength(100).IsRequired();
            entity.HasIndex(x => new { x.Deployment, x.EffectiveFrom });
        });

        modelBuilder.Entity<ConfigVersion>(entity =>
        {
            entity.ToTable("ConfigVersions");
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.Version).IsUnique();
            entity.Property(x => x.ConfigJson).IsRequired();
            entity.Property(x => x.CreatedBy).HasMaxLength(64);
            entity.Property(x => x.Comment).HasMaxLength(400);
        });

        modelBuilder.Entity<BudgetEntity>(entity =>
        {
            entity.ToTable("Budgets");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(26);
            entity.Property(x => x.TenantId).HasMaxLength(26).IsRequired();
            entity.Property(x => x.TeamId).HasMaxLength(26);
            entity.Property(x => x.App).HasMaxLength(100);
            entity.HasIndex(x => new { x.TenantId, x.TeamId, x.App });
        });

        modelBuilder.Entity<AlertEntity>(entity =>
        {
            entity.ToTable("Alerts");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(26);
            entity.Property(x => x.TenantId).HasMaxLength(26).IsRequired();
            entity.Property(x => x.BudgetId).HasMaxLength(26);
            entity.Property(x => x.Type).HasMaxLength(50).IsRequired();
            entity.Property(x => x.Period).HasMaxLength(7).IsRequired();
            entity.Property(x => x.Message).HasMaxLength(500).IsRequired();
            entity.Property(x => x.DeliveryError).HasMaxLength(500);
            entity.HasIndex(x => new { x.BudgetId, x.Period, x.ThresholdPercent }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt });
        });

        modelBuilder.Entity<AuditEntry>(entity =>
        {
            entity.ToTable("AuditLog");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(26);
            entity.Property(x => x.TenantId).HasMaxLength(26);
            entity.Property(x => x.ActorKeyId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.ActorPrefix).HasMaxLength(16).IsRequired();
            entity.Property(x => x.ActorRole).HasMaxLength(16).IsRequired();
            entity.Property(x => x.Action).HasMaxLength(64).IsRequired();
            entity.Property(x => x.TargetType).HasMaxLength(32).IsRequired();
            entity.Property(x => x.TargetId).HasMaxLength(64);
            entity.Property(x => x.DetailJson).HasMaxLength(4000);
            entity.HasIndex(x => x.CreatedAt);
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt });
        });

        modelBuilder.Entity<RequestRecord>(entity =>
        {
            entity.ToTable("Requests");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(26);
            entity.Property(x => x.TenantId).HasMaxLength(26).IsRequired();
            entity.Property(x => x.TeamId).HasMaxLength(26);
            entity.Property(x => x.KeyId).HasMaxLength(64).IsRequired();
            entity.Property(x => x.App).HasMaxLength(100);
            entity.Property(x => x.Feature).HasMaxLength(100);
            entity.Property(x => x.UserHash).HasMaxLength(64);
            entity.Property(x => x.Tags).HasMaxLength(400);
            entity.Property(x => x.ExperimentId).HasMaxLength(100);
            entity.Property(x => x.Variant).HasMaxLength(50);
            entity.Property(x => x.RequestedModel).HasMaxLength(100).IsRequired();
            entity.Property(x => x.ServedDeployment).HasMaxLength(100);
            entity.Property(x => x.RouteReason).HasMaxLength(200);
            entity.Property(x => x.FallbackFrom).HasMaxLength(100);
            entity.Property(x => x.CacheStatus).HasMaxLength(20).IsRequired();
            entity.Property(x => x.ErrorCode).HasMaxLength(100);
            entity.Property(x => x.FinishReason).HasMaxLength(40);
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantId, x.App, x.CreatedAt });
            entity.HasIndex(x => new { x.ExperimentId, x.Variant });
        });

        modelBuilder.Entity<RequestPayloadEntity>(entity =>
        {
            entity.ToTable("RequestPayloads");
            entity.HasKey(x => x.RequestId);
            entity.Property(x => x.RequestId).HasMaxLength(26);
            entity.Property(x => x.TenantId).HasMaxLength(26).IsRequired();
            entity.Property(x => x.PromptRedacted).IsRequired();
            entity.HasIndex(x => x.ExpiresAt);
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt });
        });

        modelBuilder.Entity<FeedbackEntity>(entity =>
        {
            entity.ToTable("Feedback");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedOnAdd();
            entity.Property(x => x.RequestId).HasMaxLength(26).IsRequired();
            entity.Property(x => x.Rating).HasMaxLength(10).IsRequired();
            entity.Property(x => x.Comment).HasMaxLength(1000);
            entity.HasIndex(x => x.RequestId);
            entity.HasOne<RequestRecord>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EvalResultEntity>(entity =>
        {
            entity.ToTable("EvalResults");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedOnAdd();
            entity.Property(x => x.RequestId).HasMaxLength(26).IsRequired();
            entity.Property(x => x.TenantId).HasMaxLength(26).IsRequired();
            entity.Property(x => x.JudgeModel).HasMaxLength(100).IsRequired();
            entity.Property(x => x.RubricVersion).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Reasoning).HasMaxLength(2000);
            entity.Property(x => x.JudgeError).HasMaxLength(200);
            entity.HasIndex(x => x.RequestId);
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt });
            entity.HasOne<RequestRecord>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EvalRunEntity>(entity =>
        {
            entity.ToTable("EvalRuns");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasMaxLength(26);
            entity.Property(x => x.TenantId).HasMaxLength(26).IsRequired();
            entity.Property(x => x.ExperimentId).HasMaxLength(100);
            entity.Property(x => x.Status).HasMaxLength(32).IsRequired();
            entity.Property(x => x.JudgeModel).HasMaxLength(100).IsRequired();
            entity.Property(x => x.RubricVersion).HasMaxLength(20).IsRequired();
            entity.Property(x => x.CreatedBy).HasMaxLength(64);
            entity.Property(x => x.Error).HasMaxLength(1000);
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt });
        });

        if (IsSqlite())
        {
            // SQLite cannot aggregate decimals reliably. Store money as scaled integers so
            // SQL SUM/GROUP BY stays exact while the application keeps using decimal.
            var costConverter = new ValueConverter<decimal, long>(
                value => (long)decimal.Round(value * CostScale, 0, MidpointRounding.AwayFromZero),
                value => value / CostScale);

            var priceConverter = new ValueConverter<decimal, long>(
                value => (long)decimal.Round(value * PriceScale, 0, MidpointRounding.AwayFromZero),
                value => value / PriceScale);

            var nullablePriceConverter = new ValueConverter<decimal?, long?>(
                value => value == null
                    ? null
                    : (long)decimal.Round(value.Value * PriceScale, 0, MidpointRounding.AwayFromZero),
                value => value == null ? null : value.Value / PriceScale);

            // SQLite cannot ORDER BY DateTimeOffset. Store UTC ticks so ordering and range
            // filters are translated to ordinary integer comparisons.
            var dateConverter = new ValueConverter<DateTimeOffset, long>(
                value => value.UtcTicks,
                value => new DateTimeOffset(value, TimeSpan.Zero));

            var nullableDateConverter = new ValueConverter<DateTimeOffset?, long?>(
                value => value == null ? null : value.Value.UtcTicks,
                value => value == null ? null : new DateTimeOffset(value.Value, TimeSpan.Zero));

            modelBuilder.Entity<RequestRecord>().Property(x => x.CreatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<RequestRecord>().Property(x => x.CostUsd).HasConversion(costConverter);
            modelBuilder.Entity<RequestRecord>().Property(x => x.CostAvoidedUsd).HasConversion(costConverter);
            modelBuilder.Entity<PriceEntity>().Property(x => x.EffectiveFrom).HasConversion(dateConverter);
            modelBuilder.Entity<PriceEntity>().Property(x => x.InPer1MUsd).HasConversion(priceConverter);
            modelBuilder.Entity<PriceEntity>().Property(x => x.OutPer1MUsd).HasConversion(priceConverter);
            modelBuilder.Entity<PriceEntity>().Property(x => x.CachedInPer1MUsd).HasConversion(nullablePriceConverter);
            modelBuilder.Entity<Tenant>().Property(x => x.CreatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<ConfigVersion>().Property(x => x.CreatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<BudgetEntity>().Property(x => x.MonthlyUsd).HasConversion(costConverter);
            modelBuilder.Entity<BudgetEntity>().Property(x => x.CreatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<BudgetEntity>().Property(x => x.UpdatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<AlertEntity>().Property(x => x.CreatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<ApiKeyEntity>().Property(x => x.CreatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<ApiKeyEntity>().Property(x => x.RevokedAt).HasConversion(nullableDateConverter);
            modelBuilder.Entity<ApiKeyEntity>().Property(x => x.LastUsedAt).HasConversion(nullableDateConverter);
            modelBuilder.Entity<AuditEntry>().Property(x => x.CreatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<RequestPayloadEntity>().Property(x => x.ExpiresAt).HasConversion(dateConverter);
            modelBuilder.Entity<RequestPayloadEntity>().Property(x => x.CreatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<FeedbackEntity>().Property(x => x.CreatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<EvalResultEntity>().Property(x => x.CreatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<EvalRunEntity>().Property(x => x.From).HasConversion(dateConverter);
            modelBuilder.Entity<EvalRunEntity>().Property(x => x.To).HasConversion(dateConverter);
            modelBuilder.Entity<EvalRunEntity>().Property(x => x.CreatedAt).HasConversion(dateConverter);
            modelBuilder.Entity<EvalRunEntity>().Property(x => x.StartedAt).HasConversion(nullableDateConverter);
            modelBuilder.Entity<EvalRunEntity>().Property(x => x.CompletedAt).HasConversion(nullableDateConverter);
        }
        else
        {
            modelBuilder.Entity<RequestRecord>().Property(x => x.CostUsd).HasPrecision(18, 8);
            modelBuilder.Entity<RequestRecord>().Property(x => x.CostAvoidedUsd).HasPrecision(18, 8);
            modelBuilder.Entity<PriceEntity>().Property(x => x.InPer1MUsd).HasPrecision(18, 6);
            modelBuilder.Entity<PriceEntity>().Property(x => x.OutPer1MUsd).HasPrecision(18, 6);
            modelBuilder.Entity<PriceEntity>().Property(x => x.CachedInPer1MUsd).HasPrecision(18, 6);
            modelBuilder.Entity<BudgetEntity>().Property(x => x.MonthlyUsd).HasPrecision(18, 8);
        }
    }

    private bool IsSqlite() =>
        Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
}
