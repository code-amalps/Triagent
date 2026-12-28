using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Triagent.Application.Jobs;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Persistence;
using Triagent.Worker;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ApprovalExpiryTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid OtherTenantId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-23T10:00:00Z");

    [Fact]
    public void Expiry_handler_job_type_matches_the_job_type_constraint()
    {
        ExpireApprovalsJobHandler.Type.ShouldBe("ExpireApprovals");
    }

    [Fact]
    public async Task Expiry_handler_marks_only_due_pending_approvals_expired_and_enqueues_resume_for_active_executions()
    {
        var now = Start.AddHours(2);
        var time = new OrchestratorTestTimeProvider(now);
        var context = new MutableTestTenantContext(TenantId);
        var options = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseInMemoryDatabase("expiry-" + Guid.NewGuid().ToString("N"))
            .AddInterceptors(new TenantSaveChangesInterceptor(context))
            .Options;
        await using var db = new OrchestratorTestDbContext(options, context);

        var activeExecutionId = Guid.NewGuid();
        var terminalExecutionId = Guid.NewGuid();
        var futureExecutionId = Guid.NewGuid();
        var dueApprovalId = Guid.NewGuid();
        var secondDueApprovalId = Guid.NewGuid();
        var terminalDueApprovalId = Guid.NewGuid();
        var futureApprovalId = Guid.NewGuid();
        var approvedExpiredId = Guid.NewGuid();
        var otherApprovalId = Guid.NewGuid();
        var otherExecutionId = Guid.NewGuid();

        SeedTenant(db, context, TenantId, () =>
        {
            db.Executions.AddRange(
                Execution(activeExecutionId, TenantId, "AwaitingApproval", "corr-exp-1"),
                Execution(terminalExecutionId, TenantId, "Succeeded", "corr-exp-2"),
                Execution(futureExecutionId, TenantId, "AwaitingApproval", "corr-future"));
            db.Approvals.AddRange(
                Approval(dueApprovalId, TenantId, activeExecutionId, "Pending", Start.AddMinutes(-5)),
                Approval(secondDueApprovalId, TenantId, activeExecutionId, "Pending", Start.AddMinutes(-10)),
                Approval(terminalDueApprovalId, TenantId, terminalExecutionId, "Pending", Start.AddMinutes(-1)),
                Approval(futureApprovalId, TenantId, futureExecutionId, "Pending", Start.AddHours(3)),
                Approval(approvedExpiredId, TenantId, activeExecutionId, "Approved", Start.AddMinutes(-5)));
        });
        SeedTenant(db, context, OtherTenantId, () =>
        {
            db.Executions.Add(Execution(otherExecutionId, OtherTenantId, "AwaitingApproval", "corr-other"));
            db.Approvals.Add(Approval(otherApprovalId, OtherTenantId, otherExecutionId, "Pending", Start.AddMinutes(-5)));
        });
        context.TenantId = TenantId;

        var queue = new RecordingJobQueue();
        var audit = new AuditLogService(db, time);
        var handler = new ExpireApprovalsJobHandler(db, context, queue, audit, time, NullLogger<ExpireApprovalsJobHandler>.Instance);
        var job = new JobLease(Guid.NewGuid(), TenantId, ExpireApprovalsJobHandler.Type, "{}", "corr-expiry-job", 1, 5, now);

        await handler.HandleAsync(job, CancellationToken.None);

        var stored = await db.Approvals.OrderBy(row => row.Id).ToListAsync();
        stored.Single(row => row.Id == dueApprovalId).Status.ShouldBe("Expired");
        stored.Single(row => row.Id == dueApprovalId).DecidedAt.ShouldBe(now);
        stored.Single(row => row.Id == secondDueApprovalId).Status.ShouldBe("Expired");
        stored.Single(row => row.Id == terminalDueApprovalId).Status.ShouldBe("Expired");
        stored.Single(row => row.Id == futureApprovalId).Status.ShouldBe("Pending");
        stored.Single(row => row.Id == futureApprovalId).DecidedAt.ShouldBeNull();
        stored.Single(row => row.Id == approvedExpiredId).Status.ShouldBe("Approved");

        var resume = queue.Enqueued.ShouldHaveSingleItem();
        resume.TenantId.ShouldBe(TenantId);
        resume.Type.ShouldBe("ResumeExecution");
        resume.CorrelationId.ShouldBe("corr-exp-1");
        JsonDocument.Parse(resume.PayloadJson).RootElement.GetProperty("executionId").GetGuid().ShouldBe(activeExecutionId);

        var audits = await db.AuditEvents.Where(row => row.Action == "approval.expired").OrderBy(row => row.EntityId).ToListAsync();
        audits.Count.ShouldBe(3);
        audits.ShouldAllBe(row => row.ActorType == "System" && row.ActorId == "approval-expiry" && row.EntityType == "approval");
        audits.Single(row => row.EntityId == dueApprovalId.ToString()).CorrelationId.ShouldBe("corr-exp-1");
        audits.Single(row => row.EntityId == dueApprovalId.ToString()).ExecutionId.ShouldBe(activeExecutionId);
        audits.ShouldAllBe(row => row.Summary.RootElement.GetProperty("trigger").GetString() == "expiry_job");
        audits.ShouldAllBe(row => row.Summary.RootElement.GetProperty("previousStatus").GetString() == "Pending");

        // Re-running the job is idempotent: nothing left to expire and no extra resume job.
        await handler.HandleAsync(job, CancellationToken.None);
        queue.Enqueued.Count.ShouldBe(1);
        (await db.AuditEvents.CountAsync(row => row.Action == "approval.expired")).ShouldBe(3);

        context.TenantId = OtherTenantId;
        var otherApproval = await db.Approvals.SingleAsync(row => row.Id == otherApprovalId);
        otherApproval.Status.ShouldBe("Pending");
        otherApproval.DecidedAt.ShouldBeNull();
        context.TenantId = TenantId;

        var mismatched = new JobLease(Guid.NewGuid(), OtherTenantId, ExpireApprovalsJobHandler.Type, "{}", "corr-mismatch", 1, 5, now);
        var mismatch = await Should.ThrowAsync<InvalidOperationException>(() => handler.HandleAsync(mismatched, CancellationToken.None));
        mismatch.Message.ShouldContain("tenant");

        var unscoped = new ExpireApprovalsJobHandler(db, new MutableTestTenantContext(null), queue, audit, time,
            NullLogger<ExpireApprovalsJobHandler>.Instance);
        var unscopedError = await Should.ThrowAsync<InvalidOperationException>(() => unscoped.HandleAsync(job, CancellationToken.None));
        unscopedError.Message.ShouldContain("tenant");
    }

    [Fact]
    public async Task Expiry_scheduler_enqueues_jobs_only_for_tenants_with_due_pending_approvals()
    {
        var now = Start.AddHours(2);
        var time = new OrchestratorTestTimeProvider(now);
        var databaseName = "expiry-scheduler-" + Guid.NewGuid().ToString("N");
        var options = new DbContextOptionsBuilder<TriagentDbContext>().UseInMemoryDatabase(databaseName).Options;
        var queue = new RecordingJobQueue();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<IJobQueue>(queue);
        services.AddScoped<IJobTenantScope, JobTenantScope>();
        services.AddScoped<ITenantContext, WorkerTenantContext>();
        services.AddScoped<TriagentDbContext>(provider => new OrchestratorTestDbContext(options, provider.GetRequiredService<ITenantContext>()));
        await using var provider = services.BuildServiceProvider();

        var dueA = Guid.NewGuid();
        var dueD = Guid.NewGuid();
        var futureB = Guid.NewGuid();
        var approvedC = Guid.NewGuid();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
            db.Tenants.AddRange(TenantRow(dueA), TenantRow(futureB), TenantRow(dueD));
            await db.SaveChangesAsync();
        }
        await SeedSchedulerTenantAsync(provider, dueA, "Pending", Start.AddMinutes(-5));
        await SeedSchedulerTenantAsync(provider, futureB, "Pending", Start.AddHours(5));
        await SeedSchedulerTenantAsync(provider, dueD, "Pending", Start.AddHours(1));
        var approvedTenant = Guid.NewGuid();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
            db.Tenants.Add(TenantRow(approvedTenant));
            await db.SaveChangesAsync();
        }
        await SeedSchedulerTenantAsync(provider, approvedTenant, "Approved", Start.AddMinutes(-5));

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ApprovalExpiryScheduler.IntervalConfigurationKey] = "60"
        }).Build();
        var scheduler = new ApprovalExpiryScheduler(provider.GetRequiredService<IServiceScopeFactory>(), configuration, time,
            NullLogger<ApprovalExpiryScheduler>.Instance);

        await scheduler.ScanAsync(CancellationToken.None);

        queue.Enqueued.Count.ShouldBe(2);
        queue.Enqueued.Select(job => job.TenantId).ShouldBe([dueA, dueD], ignoreOrder: true);
        queue.Enqueued.ShouldAllBe(job => job.Type == ExpireApprovalsJobHandler.Type && job.PayloadJson == "{}");
        queue.Enqueued.Single(job => job.TenantId == dueA).CorrelationId.ShouldBe($"approval-expiry-{dueA:N}");
        queue.Enqueued.Single(job => job.TenantId == dueD).CorrelationId.ShouldBe($"approval-expiry-{dueD:N}");
    }

    private static Tenant TenantRow(Guid id) => new()
    {
        Id = id, Name = "Synthetic Tenant", Slug = "tenant-" + id.ToString("N")[..8], Settings = JsonDocument.Parse("{}"), CreatedAt = Start
    };

    private static async Task SeedSchedulerTenantAsync(IServiceProvider provider, Guid tenantId, string approvalStatus, DateTimeOffset expiresAt)
    {
        await using var scope = provider.CreateAsyncScope();
        var tenantScope = scope.ServiceProvider.GetRequiredService<IJobTenantScope>();
        using var _ = tenantScope.Begin(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
        var executionId = Guid.NewGuid();
        db.Executions.Add(Execution(executionId, tenantId, "AwaitingApproval", "corr-" + tenantId.ToString("N")[..8]));
        db.Approvals.Add(Approval(Guid.NewGuid(), tenantId, executionId, approvalStatus, expiresAt));
        await db.SaveChangesAsync();
    }

    private static void SeedTenant(TriagentDbContext db, MutableTestTenantContext context, Guid tenantId, Action seed)
    {
        context.TenantId = tenantId;
        seed();
        db.SaveChanges();
    }

    private static Execution Execution(Guid id, Guid tenantId, string status, string correlationId) => new()
    {
        Id = id, TenantId = tenantId, TicketId = Guid.NewGuid(), Status = status, Outcome = "None", CorrelationId = correlationId,
        AgentConfigSnapshot = JsonDocument.Parse("{}"), CreatedAt = Start,
        CompletedAt = status is "Succeeded" or "Failed" or "Abstained" or "Cancelled" ? Start.AddMinutes(1) : null
    };

    private static Approval Approval(Guid id, Guid tenantId, Guid executionId, string status, DateTimeOffset expiresAt) => new()
    {
        Id = id, TenantId = tenantId, ExecutionId = executionId, ToolName = "billing.issue_refund",
        ProposedArgs = JsonDocument.Parse("""{"order_id":"ord-1","amount":149.99}"""), ArgsHash = "hash-" + id.ToString("N")[..8],
        RiskLevel = "WriteHigh", Reason = "Synthetic reason", PolicyRuleIds = ["POL-050"], Status = status,
        RequestedAt = Start.AddHours(-1), ExpiresAt = expiresAt
    };
}
