using Microsoft.EntityFrameworkCore;
using TokenGate.Core.Metering;
using TokenGate.Evaluation.Evaluation;
using TokenGate.Persistence;

namespace TokenGate.Api.Evaluation;

/// <summary>Score distribution and examples for one variant.</summary>
public sealed record VariantEvaluation(
    string Variant,
    long Requests,
    long Judged,
    long JudgeErrors,
    double? MeanScore,
    double? StandardDeviation,
    double? CiLower,
    double? CiUpper,
    double? Correctness,
    double? Helpfulness,
    double? Groundedness,
    long ThumbsUp,
    long ThumbsDown,
    double? ThumbsRatio,
    decimal CostUsd,
    decimal CostPer1kUsd,
    int P50LatencyMs,
    int P95LatencyMs,
    IReadOnlyList<int> ScoreDistribution,
    IReadOnlyList<WorstExample> WorstExamples);

public sealed record WorstExample(
    string RequestId,
    string Variant,
    double Score,
    string PromptExcerpt,
    string? Reasoning);

public sealed record EvalCompareResult(
    string? ExperimentId,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<VariantEvaluation> Variants);

/// <summary>Read-side queries for the evaluation comparison view.</summary>
public sealed class EvalQueryService
{
    private readonly TokenGateDbContext _db;

    public EvalQueryService(TokenGateDbContext db)
    {
        _db = db;
    }

    public async Task<EvalCompareResult> CompareAsync(
        string? tenantId,
        string? experimentId,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        var requestQuery = _db.Requests.AsNoTracking()
            .Where(request => request.CreatedAt >= from && request.CreatedAt <= to && !request.Internal);

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            requestQuery = requestQuery.Where(request => request.TenantId == tenantId);
        }

        if (!string.IsNullOrWhiteSpace(experimentId))
        {
            requestQuery = requestQuery.Where(request => request.ExperimentId == experimentId);
        }

        var requests = await requestQuery
            .Select(request => new RequestRow(
                request.Id,
                request.TenantId,
                request.Variant,
                request.ServedDeployment,
                request.CostUsd,
                request.LatencyMs))
            .Take(50_000)
            .ToListAsync(cancellationToken);

        var requestIds = requests.Select(request => request.Id).ToList();
        var evals = await _db.EvalResults
            .AsNoTracking()
            .Where(result => requestIds.Contains(result.RequestId))
            .ToListAsync(cancellationToken);

        var feedback = await _db.Feedback
            .AsNoTracking()
            .Where(item => requestIds.Contains(item.RequestId))
            .Select(item => new FeedbackRow(item.RequestId, item.Rating))
            .ToListAsync(cancellationToken);

        var variantOfRequest = requests.ToDictionary(
            request => request.Id,
            request => VariantName(request.Variant, request.ServedDeployment),
            StringComparer.Ordinal);

        var evalsByVariant = evals
            .Where(evaluation => variantOfRequest.ContainsKey(evaluation.RequestId))
            .GroupBy(evaluation => variantOfRequest[evaluation.RequestId])
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        var feedbackByVariant = feedback
            .Where(item => variantOfRequest.ContainsKey(item.RequestId))
            .GroupBy(item => variantOfRequest[item.RequestId])
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        var variants = requests
            .GroupBy(request => VariantName(request.Variant, request.ServedDeployment))
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var results = new List<VariantEvaluation>(variants.Count);
        foreach (var group in variants)
        {
            var variant = group.Key;
            var variantRequests = group.ToList();
            var variantEvals = evalsByVariant.GetValueOrDefault(variant) ?? [];
            var scored = variantEvals
                .Where(evaluation => evaluation.Correctness is not null && evaluation.Helpfulness is not null)
                .Select(evaluation => new ScoreRow(
                    evaluation.RequestId,
                    (evaluation.Correctness!.Value + evaluation.Helpfulness!.Value) / 2.0,
                    evaluation.Correctness,
                    evaluation.Helpfulness,
                    evaluation.Groundedness,
                    evaluation.Reasoning))
                .ToList();

            var scores = scored.Select(row => row.Score).ToList();
            var ci = BootstrapStatistics.MeanConfidenceInterval(scores);
            var variantFeedback = feedbackByVariant.GetValueOrDefault(variant) ?? [];
            var thumbsUp = variantFeedback.LongCount(item => item.Rating == "up");
            var thumbsDown = variantFeedback.LongCount(item => item.Rating == "down");
            var thumbsTotal = thumbsUp + thumbsDown;
            var latencies = variantRequests.Select(request => request.LatencyMs).OrderBy(value => value).ToArray();
            var distribution = Enumerable.Range(1, 5)
                .Select(score => scored.Count(row => (int)Math.Round(row.Score, MidpointRounding.AwayFromZero) == score))
                .ToArray();

            var worst = scored
                .OrderBy(row => row.Score)
                .ThenBy(row => row.RequestId, StringComparer.Ordinal)
                .Take(5)
                .ToList();
            var worstIds = worst.Select(row => row.RequestId).ToArray();
            var payloads = await _db.RequestPayloads
                .AsNoTracking()
                .Where(payload => worstIds.Contains(payload.RequestId))
                .Select(payload => new { payload.RequestId, payload.PromptRedacted })
                .ToDictionaryAsync(item => item.RequestId, item => item.PromptRedacted, cancellationToken);

            var worstExamples = worst.Select(row => new WorstExample(
                row.RequestId,
                variant,
                row.Score,
                Excerpt(payloads.GetValueOrDefault(row.RequestId)),
                row.Reasoning)).ToList();

            results.Add(new VariantEvaluation(
                variant,
                variantRequests.Count,
                scored.Count,
                variantEvals.Count(evaluation => evaluation.JudgeError is not null),
                scores.Count == 0 ? null : ci.Mean,
                scores.Count == 0 ? null : ci.StandardDeviation,
                scores.Count == 0 ? null : ci.Lower,
                scores.Count == 0 ? null : ci.Upper,
                Average(scored.Select(row => (double?)row.Correctness)),
                Average(scored.Select(row => (double?)row.Helpfulness)),
                Average(scored.Select(row => (double?)row.Groundedness)),
                thumbsUp,
                thumbsDown,
                thumbsTotal == 0 ? null : (double)thumbsUp / thumbsTotal,
                group.Sum(request => request.CostUsd),
                group.Count() == 0 ? 0 : group.Sum(request => request.CostUsd) / group.Count() * 1000m,
                Percentile(latencies, 0.50),
                Percentile(latencies, 0.95),
                distribution,
                worstExamples));
        }

        return new EvalCompareResult(experimentId, from, to, results);
    }

    private static double? Average(IEnumerable<double?> values)
    {
        var present = values.Where(value => value is not null).Select(value => value!.Value).ToList();
        return present.Count == 0 ? null : present.Average();
    }

    private static int Percentile(IReadOnlyList<int> sorted, double percentile) =>
        sorted.Count == 0
            ? 0
            : (int)Math.Round(BootstrapStatistics.PercentileSorted(
                sorted.Select(value => (double)value).ToArray(),
                percentile));

    private static string VariantName(string? variant, string? deployment) =>
        string.IsNullOrWhiteSpace(variant)
            ? string.IsNullOrWhiteSpace(deployment) ? "(none)" : deployment!
            : variant;

    private static string Excerpt(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return "(payload not retained)";
        }

        var normalized = prompt.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return normalized.Length <= 240 ? normalized : normalized[..240] + "...";
    }

    private sealed record RequestRow(
        string Id,
        string TenantId,
        string? Variant,
        string? ServedDeployment,
        decimal CostUsd,
        int LatencyMs);

    private sealed record FeedbackRow(string RequestId, string Rating);

    private sealed record ScoreRow(
        string RequestId,
        double Score,
        int? Correctness,
        int? Helpfulness,
        int? Groundedness,
        string? Reasoning);
}
