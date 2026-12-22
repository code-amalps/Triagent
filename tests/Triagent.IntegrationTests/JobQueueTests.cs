using Microsoft.EntityFrameworkCore;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Application.Jobs;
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
