using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TokenGate.Api.Evaluation;
using TokenGate.Evaluation.Evaluation;
using TokenGate.Persistence;
using TokenGate.Persistence.Entities;
using TokenGate.Persistence.Metering;

namespace TokenGate.Evaluation.Tests;

public sealed class EvaluationPersistenceTests
{
    private static async Task<(SqliteConnection Connection, TokenGateDbContext Db)> CreateDbAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<TokenGateDbContext>()
            .UseSqlite(connection)
            .Options;
        var db = new TokenGateDbContext(options);
        await db.Database.EnsureCreatedAsync();
        return (connection, db);
    }

    [Fact]
    public async Task Retention_deletes_only_expired_payloads()
    {
        var (connection, db) = await CreateDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var now = DateTimeOffset.UtcNow;
        db.RequestPayloads.AddRange(
            new RequestPayloadEntity
            {
                RequestId = "expired",
                TenantId = "tenant",
                PromptRedacted = "old",
                ExpiresAt = now.AddMinutes(-1),
                CreatedAt = now.AddDays(-31)
            },
            new RequestPayloadEntity
            {
                RequestId = "retained",
                TenantId = "tenant",
                PromptRedacted = "new",
                ExpiresAt = now.AddDays(1),
                CreatedAt = now
            });
        await db.SaveChangesAsync();

        var deleted = await PayloadRetentionService.DeleteExpiredAsync(db, now);

        deleted.Should().Be(1);
        (await db.RequestPayloads.Select(payload => payload.RequestId).ToListAsync())
            .Should().Equal("retained");
    }

    [Fact]
    public async Task Demo_seed_produces_two_variants_and_a_smaller_large_gap()
    {
        var (connection, db) = await CreateDbAsync();
        await using var _ = connection;
        await using var __ = db;

        db.Tenants.Add(new Tenant { Id = "tenant", Name = "Test" });
        db.Teams.Add(new Team { Id = "team", TenantId = "tenant", Name = "Team" });
        await db.SaveChangesAsync();

        var created = await EvaluationDemoSeeder.SeedAsync(db, "tenant", "team", CancellationToken.None);
        await db.SaveChangesAsync();

        created.Should().Be(40);
        (await EvaluationDemoSeeder.SeedAsync(db, "tenant", "team", CancellationToken.None))
            .Should().Be(0, "demo seeding must be idempotent");

        var now = DateTimeOffset.UtcNow;
        var result = await new EvalQueryService(db).CompareAsync(
            "tenant",
            EvaluationDemoSeeder.ExperimentId,
            now.AddHours(-3),
            now.AddMinutes(1),
            CancellationToken.None);

        result.Variants.Should().HaveCount(2);
        var small = result.Variants.Single(variant => variant.Variant == "mock-small");
        var large = result.Variants.Single(variant => variant.Variant == "mock-large");

        small.Requests.Should().Be(20);
        large.Requests.Should().Be(20);
        small.Judged.Should().Be(20);
        large.Judged.Should().Be(20);
        small.MeanScore.Should().NotBeNull();
        large.MeanScore.Should().NotBeNull();
        large.MeanScore!.Value.Should().BeGreaterThan(small.MeanScore!.Value);
        small.CiLower.Should().NotBeNull();
        small.CiUpper.Should().NotBeNull();
        small.ScoreDistribution.Sum().Should().Be(20);
        small.WorstExamples.Should().NotBeEmpty();
        small.WorstExamples.First().PromptExcerpt.Should().NotBeNullOrWhiteSpace();
        small.ThumbsUp.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Guess_of_the_judge_rubric_version_is_stable()
    {
        // Guard against accidental rubric bumps that invalidate historical eval rows.
        JudgeRubric.Version.Should().Be("v1");
    }

    [Fact]
    public async Task Internal_judge_rows_are_excluded_from_savings_but_still_costed()
    {
        var (connection, db) = await CreateDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var now = DateTimeOffset.UtcNow;
        db.Tenants.Add(new Tenant { Id = "tenant", Name = "Test" });
        await db.SaveChangesAsync();

        db.Requests.AddRange(
            new TokenGate.Core.Metering.RequestRecord
            {
                Id = "external",
                TenantId = "tenant",
                KeyId = "key",
                RequestedModel = "tg-auto",
                CacheStatus = "HIT-EXACT",
                TokensSaved = 100,
                CostUsd = 0.5m,
                CostAvoidedUsd = 0.25m,
                StatusCode = 200,
                CreatedAt = now
            },
            new TokenGate.Core.Metering.RequestRecord
            {
                Id = "judge",
                TenantId = "tenant",
                KeyId = "judge",
                App = "evaluation",
                RequestedModel = "mock-large",
                Internal = true,
                TokensSaved = 900,
                CostUsd = 0.1m,
                CostAvoidedUsd = 9m,
                StatusCode = 200,
                CreatedAt = now
            });
        await db.SaveChangesAsync();

        var summary = await new TokenGate.Persistence.Admin.AdminQueryService(db).GetSummaryAsync(
            new TokenGate.Persistence.Admin.UsageFilter(
                now.AddMinutes(-1),
                now.AddMinutes(1),
                "tenant",
                null,
                null,
                null,
                null,
                null,
                null),
            CancellationToken.None);

        summary.Requests.Should().Be(2);
        summary.CostUsd.Should().Be(0.6m);
        summary.TokensSaved.Should().Be(100);
        summary.CostAvoidedUsd.Should().Be(0.25m);
        summary.InternalRequests.Should().Be(1);
        summary.InternalCostUsd.Should().Be(0.1m);
    }
}
