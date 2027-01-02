using Microsoft.EntityFrameworkCore;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Application.Jobs;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Jobs;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class JobQueueTests
{
    [Fact]
    public async Task Concurrent_claims_are_exclusive_and_retry_dead_letter_and_expired_lock_reclaim_work()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_jobs")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var tenantId = Guid.NewGuid();
        var now = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var options = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using (var db = new TriagentDbContext(options))
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id, name, slug, settings, created_at) VALUES ({tenantId}, 'Job Test', 'job-test', '{{}}'::jsonb, now())");
        }

        var retryPolicy = new FixedRetryDelayProvider(TimeSpan.FromSeconds(5));
        var firstId = await EnqueueAsync(options, tenantId, now, retryPolicy, maxAttempts: 2);
        await using var firstDb = new TriagentDbContext(options);
        await using var secondDb = new TriagentDbContext(options);
        var firstQueue = new PostgresJobQueue(firstDb, now, retryPolicy);
        var secondQueue = new PostgresJobQueue(secondDb, now, retryPolicy);
        var parallelClaims = await Task.WhenAll(
            firstQueue.ClaimNextAsync("worker-one", TimeSpan.FromMinutes(2)),
            secondQueue.ClaimNextAsync("worker-two", TimeSpan.FromMinutes(2)));
        parallelClaims.Count(lease => lease is not null).ShouldBe(1);
        var firstLease = parallelClaims.Single(lease => lease is not null)!;
        firstLease.Id.ShouldBe(firstId);
        var firstOwner = firstLease.Attempt == 1 ? "worker-one" : "worker-two";
        var secondOwner = firstOwner == "worker-one" ? "worker-two" : "worker-one";
        var owningQueue = firstOwner == "worker-one" ? firstQueue : secondQueue;
        var otherQueue = firstOwner == "worker-one" ? secondQueue : firstQueue;
        (await otherQueue.CompleteAsync(firstId, secondOwner)).ShouldBeFalse();
        (await owningQueue.HeartbeatAsync(firstId, firstOwner, TimeSpan.FromMinutes(2))).ShouldBeTrue();

        now.Advance(TimeSpan.FromMinutes(3));
        var reclaimed = await otherQueue.ClaimNextAsync("worker-reclaimed", TimeSpan.FromMinutes(2));
        reclaimed.ShouldNotBeNull();
        reclaimed.Id.ShouldBe(firstId);
        reclaimed.Attempt.ShouldBe(2);
        (await owningQueue.CompleteAsync(firstId, firstOwner)).ShouldBeFalse();
        var deadLetter = await otherQueue.FailAsync(firstId, "worker-reclaimed", "SyntheticFailure");
        deadLetter.ShouldNotBeNull();
        deadLetter.DeadLettered.ShouldBeTrue();
        deadLetter.Retried.ShouldBeFalse();

        var retryId = await EnqueueAsync(options, tenantId, now, retryPolicy, maxAttempts: 2);
        var retryLease = await firstQueue.ClaimNextAsync("worker-retry", TimeSpan.FromMinutes(2));
        retryLease.ShouldNotBeNull();
        retryLease.Id.ShouldBe(retryId);
        var retried = await firstQueue.FailAsync(retryId, "worker-retry", "SyntheticFailure");
        retried.ShouldNotBeNull();
        retried.Retried.ShouldBeTrue();
        retried.DeadLettered.ShouldBeFalse();
        retried.RunAfter.ShouldBe(now.GetUtcNow() + TimeSpan.FromSeconds(5));
        (await secondQueue.ClaimNextAsync("worker-early", TimeSpan.FromMinutes(2))).ShouldBeNull();
        now.Advance(TimeSpan.FromSeconds(6));
        var finalAttempt = await secondQueue.ClaimNextAsync("worker-final", TimeSpan.FromMinutes(2));
        finalAttempt.ShouldNotBeNull();
        finalAttempt.Attempt.ShouldBe(2);
        (await secondQueue.FailAsync(retryId, "worker-final", "SyntheticFailure"))!.DeadLettered.ShouldBeTrue();
    }

    [Fact]
    public async Task Heartbeat_renewal_keeps_a_running_job_owned_past_its_original_lease()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_jobs_heartbeat")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var tenantId = Guid.NewGuid();
        var now = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var options = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using (var db = new TriagentDbContext(options))
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id, name, slug, settings, created_at) VALUES ({tenantId}, 'Heartbeat Test', 'heartbeat-test', '{{}}'::jsonb, now())");
        }

        var retryPolicy = new FixedRetryDelayProvider(TimeSpan.FromSeconds(5));
        var jobId = await EnqueueAsync(options, tenantId, now, retryPolicy, maxAttempts: 3);
        await using var ownerDb = new TriagentDbContext(options);
        await using var otherDb = new TriagentDbContext(options);
        var ownerQueue = new PostgresJobQueue(ownerDb, now, retryPolicy);
        var otherQueue = new PostgresJobQueue(otherDb, now, retryPolicy);

        var lease = await ownerQueue.ClaimNextAsync("worker-heartbeat", TimeSpan.FromMinutes(2));
        lease.ShouldNotBeNull();
        lease.Id.ShouldBe(jobId);

        // 90s after the claim, before the 2m lease expires, the worker renews it for another 2m.
        now.Advance(TimeSpan.FromSeconds(90));
        (await ownerQueue.HeartbeatAsync(jobId, "worker-heartbeat", TimeSpan.FromMinutes(2))).ShouldBeTrue();

        // Another 90s later the original lease would have expired, but renewal kept the job owned and unreclaimable.
        now.Advance(TimeSpan.FromSeconds(90));
        (await otherQueue.ClaimNextAsync("worker-other", TimeSpan.FromMinutes(2))).ShouldBeNull();
        (await ownerQueue.CompleteAsync(jobId, "worker-heartbeat")).ShouldBeTrue();
    }

    [Fact]
    public async Task List_replay_and_execution_attachment_are_tenant_scoped_state_checked_and_replay_limited()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_jobs_replay")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var now = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var options = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using (var db = new TriagentDbContext(options))
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id, name, slug, settings, created_at) VALUES ({tenantA}, 'Replay Tenant A', 'replay-tenant-a', '{{}}'::jsonb, now())");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id, name, slug, settings, created_at) VALUES ({tenantB}, 'Replay Tenant B', 'replay-tenant-b', '{{}}'::jsonb, now())");
        }

        var executionId = await SeedExecutionAsync(postgres.GetConnectionString(), tenantA);
        var retryPolicy = new FixedRetryDelayProvider(TimeSpan.FromSeconds(5));
        await using var dbA = new TriagentDbContext(options);
        await using var dbB = new TriagentDbContext(options);
        var queueA = new PostgresJobQueue(dbA, now, retryPolicy);
        var queueB = new PostgresJobQueue(dbB, now, retryPolicy);

        var foreignAttachJob = await queueB.EnqueueAsync(tenantB, "Other", "{}", "corr-replay-b", maxAttempts: 1);
        (await queueB.AttachExecutionAsync(foreignAttachJob, tenantB, executionId)).ShouldBeFalse();
        // The foreign job is claimed first in FIFO order and parked as Succeeded so it cannot interfere later.
        var warmup = await queueB.ClaimNextAsync("worker-foreign", TimeSpan.FromMinutes(2));
        warmup.ShouldNotBeNull();
        warmup.Id.ShouldBe(foreignAttachJob);
        (await queueB.CompleteAsync(foreignAttachJob, "worker-foreign")).ShouldBeTrue();

        var deadJob = await queueA.EnqueueAsync(tenantA, "RunExecution", $$"""{"executionId":"{{executionId}}"}""", "corr-replay-a", maxAttempts: 1);
        (await queueA.AttachExecutionAsync(deadJob, tenantA, executionId)).ShouldBeTrue();
        (await queueA.AttachExecutionAsync(deadJob, tenantB, executionId)).ShouldBeFalse();

        var invalidState = await queueA.ReplayAsync(tenantA, deadJob);
        invalidState.Outcome.ShouldBe(JobReplayOutcome.InvalidState);
        invalidState.PreviousStatus.ShouldBe(JobQueueStatuses.Queued);
        (await queueA.ReplayAsync(tenantB, deadJob)).Outcome.ShouldBe(JobReplayOutcome.NotFound);

        var lease = await queueA.ClaimNextAsync("worker-a", TimeSpan.FromMinutes(2));
        lease.ShouldNotBeNull();
        lease.Id.ShouldBe(deadJob);
        lease.ReplayCount.ShouldBe(0);
        var failed = await queueA.FailAsync(deadJob, "worker-a", "SyntheticFailure");
        failed.ShouldNotBeNull();
        failed.DeadLettered.ShouldBeTrue();

        var deadPage = await queueA.ListAsync(tenantA, JobQueueStatuses.DeadLetter, 1, 25);
        deadPage.Total.ShouldBe(1);
        var listed = deadPage.Items.ShouldHaveSingleItem();
        listed.Id.ShouldBe(deadJob);
        listed.Status.ShouldBe(JobQueueStatuses.DeadLetter);
        listed.ExecutionId.ShouldBe(executionId);
        listed.CorrelationId.ShouldBe("corr-replay-a");
        listed.Attempts.ShouldBe(1);
        listed.MaxAttempts.ShouldBe(1);
        listed.ReplayCount.ShouldBe(0);
        listed.MaxReplays.ShouldBe(3);
        listed.LastError.ShouldBe("SyntheticFailure");
        listed.DeadLetteredAt.ShouldNotBeNull();
        (await queueB.ListAsync(tenantB, JobQueueStatuses.DeadLetter, 1, 25)).Total.ShouldBe(0);
        (await queueA.ListAsync(tenantA, JobQueueStatuses.Succeeded, 1, 25)).Total.ShouldBe(0);
        (await queueA.ListAsync(tenantA, null, 1, 25)).Items.Select(item => item.Id).ShouldContain(deadJob);

        var replayed = await queueA.ReplayAsync(tenantA, deadJob);
        replayed.Outcome.ShouldBe(JobReplayOutcome.Replayed);
        replayed.PreviousStatus.ShouldBe(JobQueueStatuses.DeadLetter);
        replayed.PreviousAttempts.ShouldBe(1);
        replayed.PreviousReplayCount.ShouldBe(0);
        replayed.PreviousLastError.ShouldBe("SyntheticFailure");
        replayed.PreviousDeadLetteredAt.ShouldNotBeNull();
        var replayedJob = replayed.Job.ShouldNotBeNull();
        replayedJob.Status.ShouldBe(JobQueueStatuses.Queued);
        replayedJob.Attempts.ShouldBe(0);
        replayedJob.ReplayCount.ShouldBe(1);
        replayedJob.LastReplayAt.ShouldBe(now.GetUtcNow());
        replayedJob.RunAfter.ShouldBe(now.GetUtcNow());
        replayedJob.DeadLetteredAt.ShouldBeNull();
        replayedJob.CompletedAt.ShouldBeNull();
        replayedJob.ExecutionId.ShouldBe(executionId);
        replayedJob.LastError.ShouldBe("SyntheticFailure");

        var replayedLease = await queueA.ClaimNextAsync("worker-a", TimeSpan.FromMinutes(2));
        replayedLease.ShouldNotBeNull();
        replayedLease.Id.ShouldBe(deadJob);
        replayedLease.Attempt.ShouldBe(1);
        replayedLease.ReplayCount.ShouldBe(1);
        (await queueA.CompleteAsync(deadJob, "worker-a")).ShouldBeTrue();
        (await queueA.ReplayAsync(tenantA, deadJob)).Outcome.ShouldBe(JobReplayOutcome.InvalidState);

        // A job can be replayed MaxReplays (default 3) times; the next request is rejected and leaves it dead-lettered.
        var limitedJob = await queueA.EnqueueAsync(tenantA, "Other", "{}", "corr-limited", maxAttempts: 1);
        for (var replay = 1; replay <= 3; replay++)
        {
            var claimed = await queueA.ClaimNextAsync("worker-limit", TimeSpan.FromMinutes(2));
            claimed.ShouldNotBeNull();
            claimed.Id.ShouldBe(limitedJob);
            (await queueA.FailAsync(limitedJob, "worker-limit", "SyntheticFailure")).ShouldNotBeNull();
            var again = await queueA.ReplayAsync(tenantA, limitedJob);
            again.Outcome.ShouldBe(JobReplayOutcome.Replayed);
            again.Job!.ReplayCount.ShouldBe(replay);
        }
        var finalClaim = await queueA.ClaimNextAsync("worker-limit", TimeSpan.FromMinutes(2));
        finalClaim.ShouldNotBeNull();
        (await queueA.FailAsync(limitedJob, "worker-limit", "SyntheticFailure"))!.DeadLettered.ShouldBeTrue();
        var limitReached = await queueA.ReplayAsync(tenantA, limitedJob);
        limitReached.Outcome.ShouldBe(JobReplayOutcome.ReplayLimitReached);
        limitReached.PreviousReplayCount.ShouldBe(3);
        limitReached.PreviousStatus.ShouldBe(JobQueueStatuses.DeadLetter);
        var remaining = await queueA.ListAsync(tenantA, JobQueueStatuses.DeadLetter, 1, 25);
        remaining.Items.ShouldHaveSingleItem().ReplayCount.ShouldBe(3);

        await queueB.EnqueueAsync(tenantB, "Other", "{}", "corr-replay-b-second", maxAttempts: 1);
        (await queueB.ListAsync(tenantB, null, 1, 25)).Total.ShouldBe(2);
        (await queueA.ListAsync(tenantA, null, 1, 25)).Items.ShouldNotContain(item => item.CorrelationId.StartsWith("corr-replay-b", StringComparison.Ordinal));

        await Should.ThrowAsync<ArgumentException>(() => queueA.ListAsync(tenantA, "Bogus", 1, 25));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => queueA.ListAsync(tenantA, null, 0, 25));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => queueA.ListAsync(tenantA, null, 1, 101));
        await Should.ThrowAsync<ArgumentException>(() => queueA.AttachExecutionAsync(deadJob, tenantA, Guid.Empty));
    }

    private static async Task<Guid> SeedExecutionAsync(string connectionString, Guid tenantId)
    {
        var tenantContext = new FixedTenantContext(tenantId);
        var scopedOptions = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(connectionString)
            .AddInterceptors(new TenantSaveChangesInterceptor(tenantContext)).Options;
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        await using var db = new TriagentDbContext(scopedOptions, tenantContext);
        db.Tickets.Add(new Ticket
        {
            Id = ticketId, Source = "manual", Subject = "Synthetic replay ticket", Body = "Synthetic body.",
            CustomerEmail = "replay@example.test", Status = "Failed", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        });
        db.Executions.Add(new Execution
        {
            Id = executionId, TicketId = ticketId, Status = "Failed", Outcome = "Escalated", CorrelationId = "corr-replay-a",
            AgentConfigSnapshot = System.Text.Json.JsonDocument.Parse("{}"), CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        return executionId;
    }

    private sealed class FixedTenantContext(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
    }

    private static async Task<Guid> EnqueueAsync(DbContextOptions<TriagentDbContext> options, Guid tenantId,
        TimeProvider timeProvider, IRetryDelayProvider retryPolicy, int maxAttempts)
    {
        await using var db = new TriagentDbContext(options);
        return await new PostgresJobQueue(db, timeProvider, retryPolicy)
            .EnqueueAsync(tenantId, "RunExecution", "{\"executionId\":\"synthetic\"}", Guid.NewGuid().ToString("N"), maxAttempts);
    }

    private sealed class MutableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset current = utcNow;
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan duration) => current += duration;
    }

    private sealed class FixedRetryDelayProvider(TimeSpan delay) : IRetryDelayProvider
    {
        public TimeSpan GetDelay(int failedAttempt) => delay;
    }
}
