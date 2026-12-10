using Microsoft.EntityFrameworkCore;
using TokenGate.Core;
using TokenGate.Core.Metering;
using TokenGate.Evaluation.Evaluation;
using TokenGate.Persistence;
using TokenGate.Persistence.Entities;

namespace TokenGate.Api.Evaluation;

/// <summary>
/// Creates deterministic A/B demo traffic so the Evaluations page has something real to draw
/// in a fresh development database. These rows are explicitly synthetic and use the same
/// request/eval/feedback tables as live traffic.
/// </summary>
public static class EvaluationDemoSeeder
{
    public const string ExperimentId = "homepage";
    private const string DemoApp = "demo-ab";

    public static async Task<int> SeedAsync(
        TokenGateDbContext db,
        string tenantId,
        string? teamId,
        CancellationToken cancellationToken)
    {
        var alreadySeeded = await db.Requests
            .AsNoTracking()
            .AnyAsync(
                request => request.TenantId == tenantId
                    && request.App == DemoApp
                    && request.ExperimentId == ExperimentId,
                cancellationToken);
        if (alreadySeeded)
        {
            return 0;
        }

        var now = DateTimeOffset.UtcNow;
        var variants = new[]
        {
            new VariantSeed("mock-small", 0.00018m, 180, 3, 4, 3),
            new VariantSeed("mock-large", 0.00072m, 320, 5, 5, 4)
        };

        var created = 0;
        foreach (var variant in variants)
        {
            for (var index = 0; index < 20; index++)
            {
                var createdAt = now.AddMinutes(-(index * 3 + (variant.Name == "mock-large" ? 1 : 0)));
                var requestId = Ulid.NewUlid(createdAt);
                var prompt = $"Summarise the refund policy for customer [REDACTED:EMAIL] order {4821 + index}.";
                var response = variant.Name == "mock-large"
                    ? $"Mock answer from {variant.Name}: refunds are available within 30 days with a receipt. Order {4821 + index} qualifies."
                    : $"Mock answer from {variant.Name}: refunds may be available. Order {4821 + index}.";

                db.Requests.Add(new RequestRecord
                {
                    Id = requestId,
                    TenantId = tenantId,
                    TeamId = teamId,
                    KeyId = "demo-seed",
                    App = DemoApp,
                    Feature = "demo-evaluation",
                    Tags = "demo,experiment",
                    ExperimentId = ExperimentId,
                    Variant = variant.Name,
                    RequestedModel = "tg-auto",
                    ServedDeployment = variant.Name,
                    RouteReason = "experiment:homepage",
                    CacheStatus = CacheStatuses.Miss,
                    PromptTokens = 120,
                    CompletionTokens = 80,
                    TokensEstimated = false,
                    CostUsd = variant.CostUsd,
                    CostAvoidedUsd = 0m,
                    LatencyMs = variant.LatencyMs + index * 3,
                    TtfbMs = variant.LatencyMs / 3,
                    StatusCode = 200,
                    FinishReason = "stop",
                    CreatedAt = createdAt
                });

                db.RequestPayloads.Add(new RequestPayloadEntity
                {
                    RequestId = requestId,
                    TenantId = tenantId,
                    PromptRedacted = prompt,
                    ResponseRedacted = response,
                    RedactionCount = 1,
                    ExpiresAt = now.AddDays(30),
                    CreatedAt = createdAt
                });

                // A few low-scoring small-variant answers give the UI useful worst examples.
                var penalty = variant.Name == "mock-small" && index % 7 == 0 ? 1 : 0;
                db.EvalResults.Add(new EvalResultEntity
                {
                    RequestId = requestId,
                    TenantId = tenantId,
                    JudgeModel = "mock-large",
                    RubricVersion = JudgeRubric.Version,
                    Correctness = Math.Max(1, variant.Correctness - penalty),
                    Helpfulness = Math.Max(1, variant.Helpfulness - penalty),
                    Groundedness = variant.Groundedness,
                    Reasoning = variant.Name == "mock-large"
                        ? "complete, clear and grounded in the policy text"
                        : "partially answers the question; policy detail is missing",
                    CreatedAt = createdAt.AddSeconds(20)
                });

                if (index % 3 == 0)
                {
                    db.Feedback.Add(new FeedbackEntity
                    {
                        RequestId = requestId,
                        Rating = index % 9 == 0 && variant.Name == "mock-small" ? "down" : "up",
                        Comment = index % 9 == 0 && variant.Name == "mock-small"
                            ? "Too vague about the refund window."
                            : null,
                        CreatedAt = createdAt.AddMinutes(1)
                    });
                }

                created++;
            }
        }

        db.EvalRuns.Add(new EvalRunEntity
        {
            Id = Ulid.NewUlid(now),
            TenantId = tenantId,
            From = now.AddHours(-2),
            To = now,
            ExperimentId = ExperimentId,
            Status = EvalRunStatuses.Completed,
            JudgeModel = "mock-large",
            RubricVersion = JudgeRubric.Version,
            Sampled = created,
            Evaluated = created,
            Errors = 0,
            CreatedBy = "demo-seed",
            CreatedAt = now,
            StartedAt = now,
            CompletedAt = now
        });

        return created;
    }

    private sealed record VariantSeed(
        string Name,
        decimal CostUsd,
        int LatencyMs,
        int Correctness,
        int Helpfulness,
        int Groundedness);
}
