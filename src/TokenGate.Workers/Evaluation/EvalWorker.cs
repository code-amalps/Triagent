using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TokenGate.Core;
using TokenGate.Core.Configuration;
using TokenGate.Core.Metering;
using TokenGate.Core.Models;
using TokenGate.Core.Pricing;
using TokenGate.Core.Resilience;
using TokenGate.Core.Routing;
using TokenGate.Core.Tokens;
using TokenGate.Evaluation.Evaluation;
using TokenGate.Persistence;
using TokenGate.Persistence.Entities;

namespace TokenGate.Workers.Evaluation;

/// <summary>
/// Judges sampled logged requests. Manual runs are queued by the admin API; the worker also
/// samples a small fraction of new payloads on an interval. Judge calls go through the
/// gateway's provider executor and are recorded with <see cref="RequestRecord.Internal"/>.
/// </summary>
public sealed class EvalWorker : BackgroundService
{
    private const string JudgeKeyId = "judge";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IProviderExecutor _executor;
    private readonly IRequestRecordWriter _records;
    private readonly IPricingService _pricing;
    private readonly IOptions<EvaluationOptions> _options;
    private readonly IOptions<RoutingOptions> _routing;
    private readonly ILogger<EvalWorker> _logger;
    private readonly ConcurrentQueue<EvalRunRequest> _manual = new();
    private readonly SemaphoreSlim _signal = new(0);

    public EvalWorker(
        IServiceScopeFactory scopeFactory,
        IProviderExecutor executor,
        IRequestRecordWriter records,
        IPricingService pricing,
        IOptions<EvaluationOptions> options,
        IOptions<RoutingOptions> routing,
        ILogger<EvalWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _executor = executor;
        _records = records;
        _pricing = pricing;
        _options = options;
        _routing = routing;
        _logger = logger;
    }

    /// <summary>Queues a run created by the admin API. Returns false when the worker is stopping.</summary>
    public bool Enqueue(EvalRunRequest request)
    {
        if (!_options.Value.Enabled)
        {
            return false;
        }

        _manual.Enqueue(request);
        _signal.Release();
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(5, _options.Value.WorkerIntervalSeconds));

        try
        {
            await Task.Delay(interval, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await DrainManualAsync(stoppingToken);
                await AutoSampleAsync(stoppingToken);

                await Task.WhenAny(
                    Task.Delay(interval, stoppingToken),
                    _signal.WaitAsync(stoppingToken));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task DrainManualAsync(CancellationToken cancellationToken)
    {
        while (_manual.TryDequeue(out var request))
        {
            try
            {
                await ProcessRunAsync(request, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Evaluation run {RunId} failed.", request.RunId);
                await MarkRunFailedAsync(request.RunId, "evaluation_run_failed", cancellationToken);
            }
        }
    }

    private async Task AutoSampleAsync(CancellationToken cancellationToken)
    {
        if (!_options.Value.Enabled)
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
            var tenants = await db.RequestPayloads
                .AsNoTracking()
                .Select(payload => payload.TenantId)
                .Distinct()
                .Take(50)
                .ToListAsync(cancellationToken);

            foreach (var tenantId in tenants)
            {
                var hasWork = await db.RequestPayloads
                    .AsNoTracking()
                    .Where(payload => payload.TenantId == tenantId && payload.ResponseRedacted != null)
                    .Join(
                        db.Requests.AsNoTracking().Where(request =>
                            !request.Internal && request.StatusCode >= 200 && request.StatusCode < 300),
                        payload => payload.RequestId,
                        request => request.Id,
                        (payload, request) => request.Id)
                    .Where(requestId => !db.EvalResults.Any(result =>
                        result.RequestId == requestId && result.RubricVersion == JudgeRubric.Version))
                    .AnyAsync(cancellationToken);

                if (!hasWork)
                {
                    continue;
                }

                var now = DateTimeOffset.UtcNow;
                var run = new EvalRunEntity
                {
                    Id = Ulid.NewUlid(now),
                    TenantId = tenantId,
                    From = now.AddHours(-24),
                    To = now,
                    Status = EvalRunStatuses.Queued,
                    JudgeModel = _options.Value.JudgeDeployment,
                    RubricVersion = JudgeRubric.Version,
                    CreatedBy = "worker",
                    CreatedAt = now
                };

                db.EvalRuns.Add(run);
                await db.SaveChangesAsync(cancellationToken);

                await ProcessRunAsync(
                    new EvalRunRequest(
                        run.Id,
                        tenantId,
                        run.From,
                        run.To,
                        ExperimentId: null,
                        Limit: Math.Max(1, _options.Value.BatchSize),
                        Automatic: true,
                        SampleRate: Math.Clamp(_options.Value.SampleRate, 0, 1)),
                    cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Automatic evaluation sampling failed; it will retry on the next interval.");
        }
    }

    private async Task ProcessRunAsync(EvalRunRequest request, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        var run = await db.EvalRuns.FirstOrDefaultAsync(x => x.Id == request.RunId, cancellationToken);
        if (run is null)
        {
            return;
        }

        if (!_routing.Value.Deployments.TryGetValue(_options.Value.JudgeDeployment, out var deployment))
        {
            run.Status = EvalRunStatuses.Failed;
            run.Error = $"judge_deployment_not_found:{_options.Value.JudgeDeployment}";
            run.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        run.Status = EvalRunStatuses.Running;
        run.StartedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        var decision = new RouteDecision(
            deployment,
            _options.Value.JudgeDeployment,
            "eval:judge");

        var candidates = await LoadCandidatesAsync(db, request, cancellationToken);
        run.Sampled = candidates.Count;

        foreach (var candidate in candidates)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var result = await JudgeAsync(
                db,
                candidate,
                decision,
                _options.Value.JudgeDeployment,
                cancellationToken);

            if (result == JudgeAttemptResult.Ok)
            {
                run.Evaluated++;
            }
            else
            {
                run.Errors++;
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        run.Status = run.Errors > 0 ? EvalRunStatuses.CompletedWithErrors : EvalRunStatuses.Completed;
        run.CompletedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task<List<JudgeCandidate>> LoadCandidatesAsync(
        TokenGateDbContext db,
        EvalRunRequest request,
        CancellationToken cancellationToken)
    {
        var query =
            from payload in db.RequestPayloads.AsNoTracking()
            join record in db.Requests.AsNoTracking() on payload.RequestId equals record.Id
            where payload.TenantId == request.TenantId
                && payload.ResponseRedacted != null
                && record.CreatedAt >= request.From
                && record.CreatedAt <= request.To
                && !record.Internal
                && record.StatusCode >= 200
                && record.StatusCode < 300
            select new
            {
                record.Id,
                record.TenantId,
                payload.PromptRedacted,
                payload.ResponseRedacted,
                record.ExperimentId
            };

        if (!string.IsNullOrWhiteSpace(request.ExperimentId))
        {
            query = query.Where(row => row.ExperimentId == request.ExperimentId);
        }

        var rows = await query
            .OrderBy(row => row.Id)
            .Take(Math.Clamp(request.Limit, 1, 500))
            .ToListAsync(cancellationToken);

        var evaluated = await db.EvalResults
            .AsNoTracking()
            .Where(result => result.RubricVersion == JudgeRubric.Version)
            .Select(result => result.RequestId)
            .ToHashSetAsync(cancellationToken);

        var sampled = new List<JudgeCandidate>(rows.Count);
        foreach (var row in rows)
        {
            if (evaluated.Contains(row.Id))
            {
                continue;
            }

            if (request.SampleRate < 1 && Random.Shared.NextDouble() >= request.SampleRate)
            {
                continue;
            }

            sampled.Add(new JudgeCandidate(
                row.Id,
                row.TenantId,
                row.PromptRedacted,
                row.ResponseRedacted!,
                row.ExperimentId));
        }

        return sampled;
    }

    private async Task<JudgeAttemptResult> JudgeAsync(
        TokenGateDbContext db,
        JudgeCandidate candidate,
        RouteDecision decision,
        string judgeModel,
        CancellationToken cancellationToken)
    {
        var hasContext = candidate.PromptRedacted.Contains("context", StringComparison.OrdinalIgnoreCase);
        var judgeRequest = JudgeRubric.BuildRequest(
            judgeModel,
            candidate.PromptRedacted,
            candidate.ResponseRedacted,
            hasContext);

        var first = await CallJudgeAsync(candidate, judgeRequest, decision, cancellationToken);
        if (JudgeRubric.TryParse(first.Content, out var score, out var error))
        {
            db.EvalResults.Add(ToEntity(candidate, judgeModel, score, null));
            return JudgeAttemptResult.Ok;
        }

        // Strict JSON: one retry, then persist judge_error. Keep the attempt count visible in
        // the internal request records so cost reports explain the retry.
        var second = await CallJudgeAsync(candidate, judgeRequest, decision, cancellationToken);
        if (JudgeRubric.TryParse(second.Content, out score, out error))
        {
            db.EvalResults.Add(ToEntity(candidate, judgeModel, score, null));
            return JudgeAttemptResult.Ok;
        }

        db.EvalResults.Add(new EvalResultEntity
        {
            RequestId = candidate.RequestId,
            TenantId = candidate.TenantId,
            JudgeModel = judgeModel,
            RubricVersion = JudgeRubric.Version,
            JudgeError = Truncate(error ?? "judge_error", 200),
            CreatedAt = DateTimeOffset.UtcNow
        });

        return JudgeAttemptResult.Failed;
    }

    private async Task<JudgeCall> CallJudgeAsync(
        JudgeCandidate candidate,
        ChatRequest judgeRequest,
        RouteDecision decision,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var completion = await _executor.CompleteAsync(
                decision,
                judgeRequest,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                cancellationToken);

            var usage = completion.Response.Usage;
            if (usage is null)
            {
                usage = new Usage
                {
                    PromptTokens = TokenEstimator.EstimatePrompt(judgeRequest, 1.3),
                    CompletionTokens = TokenEstimator.Estimate(
                        completion.Response.Choices.FirstOrDefault()?.Message.GetText() ?? string.Empty,
                        1.3)
                };
                usage.TotalTokens = usage.PromptTokens + usage.CompletionTokens;
            }

            var cost = _pricing.CalculateCost(decision.Deployment, usage);
            RecordJudgeCall(
                candidate,
                decision.DeploymentName,
                usage,
                cost,
                stopwatch.ElapsedMilliseconds,
                statusCode: 200,
                errorCode: null);

            return new JudgeCall(
                completion.Response.Choices.FirstOrDefault()?.Message.GetText(),
                null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            RecordJudgeCall(
                candidate,
                decision.DeploymentName,
                new Usage(),
                0m,
                stopwatch.ElapsedMilliseconds,
                statusCode: 502,
                errorCode: "judge_provider_error");

            _logger.LogWarning(ex, "Judge provider call failed for request {RequestId}.", candidate.RequestId);
            return new JudgeCall(null, "judge provider call failed");
        }
    }

    private void RecordJudgeCall(
        JudgeCandidate candidate,
        string deployment,
        Usage usage,
        decimal cost,
        long latencyMs,
        int statusCode,
        string? errorCode)
    {
        _records.TryEnqueue(new RequestRecord
        {
            Id = Ulid.NewUlid(),
            TenantId = candidate.TenantId,
            KeyId = JudgeKeyId,
            App = "evaluation",
            Feature = "judge",
            RequestedModel = deployment,
            ServedDeployment = deployment,
            RouteReason = "eval:judge",
            CacheStatus = CacheStatuses.Bypass,
            Internal = true,
            PromptTokens = usage.PromptTokens,
            CompletionTokens = usage.CompletionTokens,
            TokensEstimated = false,
            CostUsd = cost,
            CostAvoidedUsd = 0m,
            LatencyMs = (int)Math.Min(int.MaxValue, latencyMs),
            StatusCode = statusCode,
            ErrorCode = errorCode,
            CreatedAt = DateTimeOffset.UtcNow
        });
    }

    private static EvalResultEntity ToEntity(
        JudgeCandidate candidate,
        string judgeModel,
        JudgeScore score,
        string? error) => new()
        {
            RequestId = candidate.RequestId,
            TenantId = candidate.TenantId,
            JudgeModel = judgeModel,
            RubricVersion = JudgeRubric.Version,
            Correctness = score.Correctness,
            Helpfulness = score.Helpfulness,
            Groundedness = score.Groundedness,
            Reasoning = score.Reasoning,
            JudgeError = error,
            CreatedAt = DateTimeOffset.UtcNow
        };

    private async Task MarkRunFailedAsync(string runId, string error, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
            var run = await db.EvalRuns.FirstOrDefaultAsync(x => x.Id == runId, cancellationToken);
            if (run is null)
            {
                return;
            }

            run.Status = EvalRunStatuses.Failed;
            run.Error = error;
            run.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not mark evaluation run {RunId} as failed.", runId);
        }
    }

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..length];

    private sealed record JudgeCandidate(
        string RequestId,
        string TenantId,
        string PromptRedacted,
        string ResponseRedacted,
        string? ExperimentId);

    private sealed record JudgeCall(string? Content, string? Error);

    private enum JudgeAttemptResult
    {
        Ok,
        Failed
    }
}
