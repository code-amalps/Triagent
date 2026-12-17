using System.Globalization;
using System.Text;
using TokenGate.Evaluation.Evaluation;

namespace TokenGate.Benchmark;

/// <summary>Repository-level facts shown in the generated report.</summary>
public sealed record BenchmarkSetup(
    DateTimeOffset GeneratedAt,
    string Runtime,
    string OperatingSystem,
    IReadOnlyList<int> Seeds,
    IReadOnlyList<string> Workloads,
    string PremiumDeployment,
    decimal PremiumInPer1M,
    decimal PremiumOutPer1M,
    decimal CheapInPer1M,
    decimal CheapOutPer1M,
    double SemanticThreshold);

/// <summary>Aggregated metrics for one workload and condition across every seed.</summary>
public sealed record BenchConditionSummary(
    string Workload,
    string ConditionId,
    string ConditionName,
    int Requests,
    long PromptTokens,
    long CompletionTokens,
    long BilledTokens,
    decimal TotalCostUsd,
    double CostPerRequest,
    ConfidenceInterval CostInterval,
    long ExactHits,
    long SemanticHits,
    long Bypasses,
    long ProviderCalls,
    long FalseReuse,
    double FalseReuseRate,
    double QualityPassRate,
    double TrimReductionPercent,
    double LatencyP50Microseconds,
    double LatencyP95Microseconds,
    double LatencyP99Microseconds,
    long CheapCalls,
    long PremiumCalls)
{
    public double ExactHitRate => Requests == 0 ? 0d : (double)ExactHits / Requests;

    public double SemanticHitRate => Requests == 0 ? 0d : (double)SemanticHits / Requests;

    public double CombinedHitRate => Requests == 0 ? 0d : (double)(ExactHits + SemanticHits) / Requests;
}

/// <summary>Writes the raw and aggregated CSVs plus the markdown report and charts.</summary>
public static class BenchmarkReport
{
    public static IReadOnlyList<BenchConditionSummary> Summarize(IReadOnlyList<BenchSeedRun> runs)
    {
        var summaries = new List<BenchConditionSummary>();
        foreach (var group in runs
                     .GroupBy(run => (run.Workload, run.ConditionId))
                     .OrderBy(group => group.Key.Workload, StringComparer.Ordinal)
                     .ThenBy(group => group.Key.ConditionId, StringComparer.Ordinal))
        {
            var requests = group.SelectMany(run => run.Requests).ToList();
            var condition = BenchmarkConditions.Get(group.Key.ConditionId);
            var costValues = requests.Select(request => (double)request.CostUsd).ToList();
            var latencies = requests.Select(request => (double)request.ElapsedMicroseconds).OrderBy(value => value).ToArray();
            var semanticHits = requests.Count(request => request.SemanticHit);
            var falseReuse = requests.Count(request => request.SemanticHit && !request.AnswerMatch);
            var original = requests.Sum(request => (long)request.OriginalPromptTokens);
            var trimmed = requests.Sum(request => (long)request.TrimmedPromptTokens);

            summaries.Add(new BenchConditionSummary(
                group.Key.Workload,
                condition.Id,
                condition.Name,
                requests.Count,
                requests.Sum(request => (long)request.PromptTokens),
                requests.Sum(request => (long)request.CompletionTokens),
                requests.Sum(request => (long)request.BilledTokens),
                requests.Sum(request => request.CostUsd),
                costValues.Count == 0 ? 0d : costValues.Average(),
                BootstrapStatistics.MeanConfidenceInterval(costValues),
                requests.Count(request => request.ExactHit),
                semanticHits,
                requests.Count(request => request.CacheStatus == "BYPASS"),
                requests.Count(request => !request.ExactHit && !request.SemanticHit),
                falseReuse,
                semanticHits == 0 ? 0d : (double)falseReuse / semanticHits,
                requests.Count == 0 ? 0d : (double)requests.Count(request => request.AnswerMatch) / requests.Count,
                original == 0 ? 0d : (double)(original - trimmed) / original,
                BootstrapStatistics.PercentileSorted(latencies, 0.50d),
                BootstrapStatistics.PercentileSorted(latencies, 0.95d),
                BootstrapStatistics.PercentileSorted(latencies, 0.99d),
                requests.Count(request => request.Deployment == "mock-small"),
                requests.Count(request => request.Deployment != "mock-small")));
        }

        return summaries;
    }

    public static void Write(
        string outputDirectory,
        IReadOnlyList<BenchSeedRun> runs,
        BenchmarkSetup setup,
        int primarySeed)
    {
        Directory.CreateDirectory(outputDirectory);
        var charts = Path.Combine(outputDirectory, "charts");
        Directory.CreateDirectory(charts);

        var summaries = Summarize(runs);
        WriteSummaryCsv(Path.Combine(outputDirectory, "bench-summary.csv"), runs);
        WriteAggregateCsv(Path.Combine(outputDirectory, "bench-aggregate.csv"), summaries);
        WriteRequestsCsv(Path.Combine(outputDirectory, "bench-requests.csv"), runs, primarySeed);
        WriteReport(Path.Combine(outputDirectory, "REPORT.md"), summaries, setup);
        WriteCostChart(Path.Combine(charts, "cost-per-request.svg"), summaries, setup);
        WriteHitRateChart(Path.Combine(charts, "cache-hit-rate.svg"), summaries);
        WriteLatencyChart(Path.Combine(charts, "pipeline-latency.svg"), summaries);
    }

    // ---------------------------------------------------------------- CSV

    private static void WriteSummaryCsv(string path, IReadOnlyList<BenchSeedRun> runs)
    {
        var builder = new StringBuilder();
        builder.AppendLine(
            "workload,condition,seed,requests,promptTokens,completionTokens,billedTokens,totalCostUsd," +
            "exactHits,semanticHits,bypasses,falseReuse,qualityPassRate,trimReductionPercent," +
            "latencyP50Micros,latencyP95Micros,latencyP99Micros");

        foreach (var run in runs
                     .OrderBy(run => run.Workload, StringComparer.Ordinal)
                     .ThenBy(run => run.ConditionId, StringComparer.Ordinal)
                     .ThenBy(run => run.Seed))
        {
            var requests = run.Requests;
            var latencies = requests.Select(request => (double)request.ElapsedMicroseconds).OrderBy(value => value).ToArray();
            var original = requests.Sum(request => (long)request.OriginalPromptTokens);
            var trimmed = requests.Sum(request => (long)request.TrimmedPromptTokens);
            var semanticHits = requests.Count(request => request.SemanticHit);
            var falseReuse = requests.Count(request => request.SemanticHit && !request.AnswerMatch);

            builder.Append(Escape(run.Workload)).Append(',')
                .Append(run.ConditionId).Append(',')
                .Append(run.Seed).Append(',')
                .Append(requests.Count).Append(',')
                .Append(requests.Sum(request => (long)request.PromptTokens)).Append(',')
                .Append(requests.Sum(request => (long)request.CompletionTokens)).Append(',')
                .Append(requests.Sum(request => (long)request.BilledTokens)).Append(',')
                .Append(requests.Sum(request => request.CostUsd).ToString("0.00000000", CultureInfo.InvariantCulture)).Append(',')
                .Append(requests.Count(request => request.ExactHit)).Append(',')
                .Append(semanticHits).Append(',')
                .Append(requests.Count(request => request.CacheStatus == "BYPASS")).Append(',')
                .Append(falseReuse).Append(',')
                .Append((requests.Count == 0 ? 0d : (double)requests.Count(request => request.AnswerMatch) / requests.Count)
                    .ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append((original == 0 ? 0d : (double)(original - trimmed) / original)
                    .ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(BootstrapStatistics.PercentileSorted(latencies, 0.50d).ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
                .Append(BootstrapStatistics.PercentileSorted(latencies, 0.95d).ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
                .Append(BootstrapStatistics.PercentileSorted(latencies, 0.99d).ToString("0.0", CultureInfo.InvariantCulture))
                .AppendLine();
        }

        Write(path, builder);
    }

    private static void WriteAggregateCsv(string path, IReadOnlyList<BenchConditionSummary> summaries)
    {
        var builder = new StringBuilder();
        builder.AppendLine(
            "workload,condition,name,requests,promptTokens,completionTokens,billedTokens,totalCostUsd," +
            "costPerRequest,costCiLow,costCiHigh,exactHits,semanticHits,bypasses,providerCalls,falseReuse," +
            "falseReuseRate,qualityPassRate,trimReductionPercent,latencyP50Micros,latencyP95Micros," +
            "latencyP99Micros,cheapCalls,premiumCalls");

        foreach (var summary in summaries)
        {
            builder.Append(Escape(summary.Workload)).Append(',')
                .Append(summary.ConditionId).Append(',')
                .Append(Escape(summary.ConditionName)).Append(',')
                .Append(summary.Requests).Append(',')
                .Append(summary.PromptTokens).Append(',')
                .Append(summary.CompletionTokens).Append(',')
                .Append(summary.BilledTokens).Append(',')
                .Append(summary.TotalCostUsd.ToString("0.00000000", CultureInfo.InvariantCulture)).Append(',')
                .Append(summary.CostPerRequest.ToString("0.00000000", CultureInfo.InvariantCulture)).Append(',')
                .Append(summary.CostInterval.Lower.ToString("0.00000000", CultureInfo.InvariantCulture)).Append(',')
                .Append(summary.CostInterval.Upper.ToString("0.00000000", CultureInfo.InvariantCulture)).Append(',')
                .Append(summary.ExactHits).Append(',')
                .Append(summary.SemanticHits).Append(',')
                .Append(summary.Bypasses).Append(',')
                .Append(summary.ProviderCalls).Append(',')
                .Append(summary.FalseReuse).Append(',')
                .Append(summary.FalseReuseRate.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(summary.QualityPassRate.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(summary.TrimReductionPercent.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(summary.LatencyP50Microseconds.ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
                .Append(summary.LatencyP95Microseconds.ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
                .Append(summary.LatencyP99Microseconds.ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
                .Append(summary.CheapCalls).Append(',')
                .Append(summary.PremiumCalls)
                .AppendLine();
        }

        Write(path, builder);
    }

    private static void WriteRequestsCsv(string path, IReadOnlyList<BenchSeedRun> runs, int primarySeed)
    {
        var builder = new StringBuilder();
        builder.AppendLine(
            "workload,condition,seed,index,expectedAnswer,servedAnswer,answerMatch,deployment,routeReason," +
            "cacheStatus,promptTokens,completionTokens,billedTokens,costUsd,originalPromptTokens," +
            "trimmedPromptTokens,similarity,elapsedMicroseconds");

        foreach (var run in runs
                     .Where(run => run.Seed == primarySeed)
                     .OrderBy(run => run.Workload, StringComparer.Ordinal)
                     .ThenBy(run => run.ConditionId, StringComparer.Ordinal))
        {
            foreach (var request in run.Requests)
            {
                builder.Append(Escape(request.Workload)).Append(',')
                    .Append(run.ConditionId).Append(',')
                    .Append(run.Seed).Append(',')
                    .Append(request.Index).Append(',')
                    .Append(Escape(request.ExpectedAnswer)).Append(',')
                    .Append(Escape(request.ServedAnswer)).Append(',')
                    .Append(request.AnswerMatch ? "true" : "false").Append(',')
                    .Append(Escape(request.Deployment)).Append(',')
                    .Append(Escape(request.RouteReason)).Append(',')
                    .Append(request.CacheStatus).Append(',')
                    .Append(request.PromptTokens).Append(',')
                    .Append(request.CompletionTokens).Append(',')
                    .Append(request.BilledTokens).Append(',')
                    .Append(request.CostUsd.ToString("0.00000000", CultureInfo.InvariantCulture)).Append(',')
                    .Append(request.OriginalPromptTokens).Append(',')
                    .Append(request.TrimmedPromptTokens).Append(',')
                    .Append(request.Similarity?.ToString("0.0000", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                    .Append(request.ElapsedMicroseconds)
                    .AppendLine();
            }
        }

        Write(path, builder);
    }

    // ---------------------------------------------------------------- report

    private static void WriteReport(
        string path,
        IReadOnlyList<BenchConditionSummary> summaries,
        BenchmarkSetup setup)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# P9 benchmark report");
        builder.AppendLine();
        builder.AppendLine($"Generated {setup.GeneratedAt:yyyy-MM-dd HH:mm} UTC by `./scripts/bench.ps1`.");
        builder.AppendLine("This is the **mock run**: it measures gateway mechanics (caching, routing, trimming, cost math)");
        builder.AppendLine("on synthetic workloads. It does not measure model quality; the labels only detect whether a");
        builder.AppendLine("cache hit replayed an answer that belongs to a different request.");
        builder.AppendLine();
        builder.AppendLine("## Summary");
        builder.AppendLine();

        foreach (var workload in setup.Workloads)
        {
            var baseline = summaries.FirstOrDefault(summary =>
                summary.Workload == workload && summary.ConditionId == "C0");
            var all = summaries.FirstOrDefault(summary =>
                summary.Workload == workload && summary.ConditionId == "C5");
            if (baseline is null || all is null)
            {
                continue;
            }

            var reduction = baseline.CostPerRequest == 0d
                ? 0d
                : (baseline.CostPerRequest - all.CostPerRequest) / baseline.CostPerRequest;
            builder.AppendLine(
                $"- **{WorkloadName(workload)}**: all features together cut cost per request by " +
                $"{reduction:P1} ({Money(baseline.CostPerRequest)} -> {Money(all.CostPerRequest)}), with " +
                $"{all.CombinedHitRate:P1} cache hit rate and {all.QualityPassRate:P2} answer-label agreement.");
        }

        builder.AppendLine();
        builder.AppendLine("The reduction is a mock-workload result at the prices below. It is not a claim about a");
        builder.AppendLine("production model or provider bill.");
        builder.AppendLine();
        builder.AppendLine("## Setup");
        builder.AppendLine();
        builder.AppendLine("| Item | Value |");
        builder.AppendLine("|---|---|");
        builder.AppendLine($"| Runtime | {setup.Runtime} |");
        builder.AppendLine($"| Operating system | {setup.OperatingSystem} |");
        builder.AppendLine($"| Seeds | {string.Join(", ", setup.Seeds)} |");
        builder.AppendLine($"| Conditions | C0 passthrough, C1 exact, C2 semantic, C3 routing, C4 trimming, C5 all |");
        builder.AppendLine($"| Premium deployment | `{setup.PremiumDeployment}` at {Money(setup.PremiumInPer1M)} in / {Money(setup.PremiumOutPer1M)} out per 1M tokens |");
        builder.AppendLine($"| Cheap deployment | `mock-small` at {Money(setup.CheapInPer1M)} in / {Money(setup.CheapOutPer1M)} out per 1M tokens |");
        builder.AppendLine($"| Semantic threshold | {setup.SemanticThreshold:0.00} ({new TokenGate.Core.Caching.DeterministicEmbedder(512).Name} embedder) |");
        builder.AppendLine("| Provider latency | Excluded (0 ms simulated provider). Latency columns are harness pipeline time only. |");
        builder.AppendLine("| Prices | The mock price table in `src/TokenGate.Api/appsettings.json`; replace it before a real run. |");
        builder.AppendLine();
        builder.AppendLine("## Workloads");
        builder.AppendLine();
        builder.AppendLine("| Workload | Shape |");
        builder.AppendLine("|---|---|");
        builder.AppendLine("| W1 support FAQ | 1,000 requests over 120 Zipf-weighted intents, 5–10 paraphrases per intent |");
        builder.AppendLine("| W2 RAG Q&A | 600 unique questions over 96 document chunks, 3–6 chunks per prompt, 10% duplicated chunk |");
        builder.AppendLine("| W3 mixed enterprise | 1,000 requests: 40% extraction, 40% chat history, 20% reasoning-heavy |");
        builder.AppendLine();
        builder.AppendLine("Correct-answer labels are synthetic. In W1 all paraphrases of one intent share a label, so");
        builder.AppendLine("reuse across paraphrases counts as correct. W2 and the reasoning slice use unique labels, so");
        builder.AppendLine("any cross-request semantic reuse there is a false reuse.");
        builder.AppendLine();

        foreach (var workload in setup.Workloads)
        {
            var rows = summaries.Where(summary => summary.Workload == workload).ToList();
            if (rows.Count == 0)
            {
                continue;
            }

            builder.AppendLine($"## {WorkloadName(workload)}");
            builder.AppendLine();
            builder.AppendLine("| Condition | Billed tokens/req | Cost/req (95% CI) | Total cost | Exact hit | Semantic hit | False reuse | Quality | p95 pipeline |");
            builder.AppendLine("|---|---|---|---|---|---|---|---|---|");
            foreach (var row in rows)
            {
                builder.AppendLine(
                    $"| {row.ConditionId} {row.ConditionName} | {row.BilledTokens / (double)row.Requests:0} | " +
                    $"{Money(row.CostPerRequest)} ({Money(row.CostInterval.Lower)}–{Money(row.CostInterval.Upper)}) | " +
                    $"{Money(row.TotalCostUsd)} | {row.ExactHitRate:P1} | {row.SemanticHitRate:P1} | " +
                    $"{row.FalseReuseRate:P2} | {row.QualityPassRate:P2} | {row.LatencyP95Microseconds / 1000d:0.000} ms |");
            }

            builder.AppendLine();
            builder.AppendLine("Isolated levers: C1, C2, C3 and C4 are each compared with C0; C5 combines them.");
            builder.AppendLine();
        }

        builder.AppendLine("![Cost per request by condition](charts/cost-per-request.svg)");
        builder.AppendLine();
        builder.AppendLine("![Cache hit rate by condition](charts/cache-hit-rate.svg)");
        builder.AppendLine();
        builder.AppendLine("![Pipeline latency by condition](charts/pipeline-latency.svg)");
        builder.AppendLine();
        builder.AppendLine("## Quality and false reuse");
        builder.AppendLine();
        builder.AppendLine("The mock provider embeds a request-specific answer label in every response. The runner checks");
        builder.AppendLine("that the label on the served response matches the label on the current request. A semantic hit");
        builder.AppendLine("with a different label is counted as false reuse. This is a cache-correctness check, not an");
        builder.AppendLine("LLM-as-judge score: the mock cannot tell a good answer from a bad one.");
        builder.AppendLine();
        builder.AppendLine("## Gateway overhead");
        builder.AppendLine();
        builder.AppendLine("The latency columns above are the in-process time for resolve, trim, cache lookup and the");
        builder.AppendLine("simulated provider call. They are not a network or provider benchmark. The separate P1");
        builder.AppendLine("measurement in `docs/benchmark/p1-overhead.md` records streaming time-to-first-byte overhead");
        builder.AppendLine("through the test host.");
        builder.AppendLine();
        builder.AppendLine("## Semantic cache tuning");
        builder.AppendLine();
        builder.AppendLine("The chosen threshold comes from the labeled pair set in `docs/benchmark/semantic-tuning.md`.");
        builder.AppendLine("Those numbers use the same deterministic embedder and are not a production embedding model.");
        builder.AppendLine();
        builder.AppendLine("## Limitations and threats to validity");
        builder.AppendLine();
        builder.AppendLine("- Synthetic workloads authored for this repository; they are not sampled from customer traffic.");
        builder.AppendLine("- The provider is deterministic and simulated. Cost changes come from tokens and cache hits,");
        builder.AppendLine("  not from a real provider's prompt-cache or quality behaviour.");
        builder.AppendLine("- Quality is answer-label agreement, not judged answer quality. A real run is required for a");
        builder.AppendLine("  quality claim.");
        builder.AppendLine("- Prices are the mock table in appsettings. Real prices change and must be recorded at run time.");
        builder.AppendLine("- The semantic embedder is lexical; a production embedder changes both hit rate and false reuse.");
        builder.AppendLine();
        builder.AppendLine("## Real-model run");
        builder.AppendLine();
        builder.AppendLine("`./scripts/bench.ps1 -Mode real` replays a capped subset against a running gateway using");
        builder.AppendLine("configured deployments and a distinct judge deployment. It is gated by environment variables");
        builder.AppendLine("(`BENCH_SPEND_CAP_USD`, `TOKENGATE_BENCH_BASE_URL`, `TOKENGATE_BENCH_API_KEY`,");
        builder.AppendLine("`TOKENGATE_BENCH_PREMIUM_MODEL`, `TOKENGATE_BENCH_AUTO_MODEL`,");
        builder.AppendLine("`TOKENGATE_BENCH_JUDGE_MODEL`), prints a worst-case cost projection, and requires `-Confirm`");
        builder.AppendLine("before any request is sent. It writes `docs/benchmark/real-run.csv`, `real-run.md`,");
        builder.AppendLine("`real-spot-check.csv` (up to 50 sampled answers) and `real-observations.jsonl`; `-Resume` skips");
        builder.AppendLine("completed rows. No real run was executed in this environment because no provider credentials");
        builder.AppendLine("are configured.");
        builder.AppendLine();
        builder.AppendLine("## Reproduce");
        builder.AppendLine();
        builder.AppendLine("```powershell");
        builder.AppendLine("./scripts/bench.ps1");
        builder.AppendLine("./scripts/bench.ps1 -Mode real -MaxCost 0.50 -PerWorkload 25");
        builder.AppendLine("./scripts/bench.ps1 -Mode real -MaxCost 0.50 -PerWorkload 25 -Confirm");
        builder.AppendLine("./scripts/bench.ps1 -Mode spot-check");
        builder.AppendLine("```");

        Write(path, builder);
    }

    private static string WorkloadName(string workload) => workload switch
    {
        WorkloadGenerator.SupportFaq => "W1 support FAQ",
        WorkloadGenerator.RagQa => "W2 RAG Q&A",
        WorkloadGenerator.MixedEnterprise => "W3 mixed enterprise",
        _ => workload
    };

    private static string Money(double value) =>
        value < 0.01d
            ? "$" + value.ToString("0.000000", CultureInfo.InvariantCulture)
            : "$" + value.ToString("0.0000", CultureInfo.InvariantCulture);

    private static string Money(decimal value) =>
        value < 0.01m
            ? "$" + value.ToString("0.000000", CultureInfo.InvariantCulture)
            : "$" + value.ToString("0.0000", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- charts

    private static void WriteCostChart(
        string path,
        IReadOnlyList<BenchConditionSummary> summaries,
        BenchmarkSetup setup)
    {
        var series = setup.Workloads
            .Select(workload => (
                Label: WorkloadName(workload),
                Values: BenchmarkConditions.All
                    .Select(condition => (double)(summaries.FirstOrDefault(summary =>
                        summary.Workload == workload && summary.ConditionId == condition.Id)?.CostPerRequest ?? 0d))
                    .ToArray()))
            .ToList();
        var labels = BenchmarkConditions.All.Select(condition => condition.Id).ToArray();
        WriteBarChart(path, "Cost per request by condition", "USD per request", labels, series, "0.000000");
    }

    private static void WriteHitRateChart(string path, IReadOnlyList<BenchConditionSummary> summaries)
    {
        var exact = new double[BenchmarkConditions.All.Count];
        var semantic = new double[BenchmarkConditions.All.Count];
        for (var index = 0; index < BenchmarkConditions.All.Count; index++)
        {
            var condition = BenchmarkConditions.All[index];
            var rows = summaries.Where(summary => summary.ConditionId == condition.Id).ToList();
            var requests = rows.Sum(row => row.Requests);
            exact[index] = requests == 0 ? 0d : (double)rows.Sum(row => row.ExactHits) / requests;
            semantic[index] = requests == 0 ? 0d : (double)rows.Sum(row => row.SemanticHits) / requests;
        }

        WriteBarChart(
            path,
            "Cache hit rate by condition (all workloads)",
            "share of requests",
            BenchmarkConditions.All.Select(condition => condition.Id).ToArray(),
            [("exact", exact), ("semantic", semantic)],
            "0.00");
    }

    private static void WriteLatencyChart(string path, IReadOnlyList<BenchConditionSummary> summaries)
    {
        var values = BenchmarkConditions.All
            .Select(condition =>
            {
                var rows = summaries.Where(summary => summary.ConditionId == condition.Id).ToList();
                var requests = rows.Sum(row => row.Requests);
                return requests == 0
                    ? 0d
                    : rows.Sum(row => row.LatencyP95Microseconds * row.Requests) / requests;
            })
            .ToArray();

        WriteBarChart(
            path,
            "p95 harness pipeline time by condition",
            "microseconds",
            BenchmarkConditions.All.Select(condition => condition.Id).ToArray(),
            [("p95", values)],
            "0");
    }

    private static void WriteBarChart(
        string path,
        string title,
        string yAxis,
        IReadOnlyList<string> labels,
        IReadOnlyList<(string Label, double[] Values)> series,
        string valueFormat)
    {
        const int width = 760;
        const int height = 380;
        const int left = 70;
        const int right = 20;
        const int top = 50;
        const int bottom = 60;
        var plotWidth = width - left - right;
        var plotHeight = height - top - bottom;
        var max = series.SelectMany(item => item.Values).DefaultIfEmpty(0d).Max();
        if (max <= 0d)
        {
            max = 1d;
        }

        var builder = new StringBuilder();
        builder.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\" role=\"img\">");
        builder.AppendLine($"<rect width=\"{width}\" height=\"{height}\" fill=\"#ffffff\"/>");
        builder.AppendLine($"<text x=\"{width / 2}\" y=\"26\" text-anchor=\"middle\" font-family=\"Segoe UI, Arial\" font-size=\"15\" fill=\"#111827\">{EscapeXml(title)}</text>");
        builder.AppendLine($"<text x=\"16\" y=\"{top + plotHeight / 2}\" text-anchor=\"middle\" transform=\"rotate(-90 16 {top + plotHeight / 2})\" font-family=\"Segoe UI, Arial\" font-size=\"11\" fill=\"#4b5563\">{EscapeXml(yAxis)}</text>");

        for (var step = 0; step <= 4; step++)
        {
            var y = top + plotHeight - (plotHeight * step / 4d);
            var value = max * step / 4d;
            builder.AppendLine($"<line x1=\"{left}\" y1=\"{y:0.#}\" x2=\"{width - right}\" y2=\"{y:0.#}\" stroke=\"#e5e7eb\"/>");
            builder.AppendLine($"<text x=\"{left - 8}\" y=\"{y + 4:0.#}\" text-anchor=\"end\" font-family=\"Segoe UI, Arial\" font-size=\"10\" fill=\"#6b7280\">{value.ToString(valueFormat, CultureInfo.InvariantCulture)}</text>");
        }

        var groupWidth = plotWidth / (double)labels.Count;
        var barWidth = groupWidth * 0.72d / Math.Max(1, series.Count);
        var colors = new[] { "#2563eb", "#f59e0b", "#10b981", "#ef4444" };
        for (var group = 0; group < labels.Count; group++)
        {
            var groupLeft = left + (group * groupWidth) + (groupWidth * 0.14d);
            for (var item = 0; item < series.Count; item++)
            {
                var value = series[item].Values[group];
                var barHeight = max == 0d ? 0d : plotHeight * (value / max);
                var x = groupLeft + (item * barWidth);
                var y = top + plotHeight - barHeight;
                builder.AppendLine($"<rect x=\"{x:0.#}\" y=\"{y:0.#}\" width=\"{Math.Max(1, barWidth - 3):0.#}\" height=\"{barHeight:0.#}\" fill=\"{colors[item % colors.Length]}\"/>");
            }

            builder.AppendLine($"<text x=\"{left + (group * groupWidth) + (groupWidth / 2):0.#}\" y=\"{height - 38}\" text-anchor=\"middle\" font-family=\"Segoe UI, Arial\" font-size=\"11\" fill=\"#374151\">{EscapeXml(labels[group])}</text>");
        }

        var legendX = left;
        for (var item = 0; item < series.Count; item++)
        {
            builder.AppendLine($"<rect x=\"{legendX}\" y=\"{height - 24}\" width=\"10\" height=\"10\" fill=\"{colors[item % colors.Length]}\"/>");
            builder.AppendLine($"<text x=\"{legendX + 15}\" y=\"{height - 15}\" font-family=\"Segoe UI, Arial\" font-size=\"11\" fill=\"#374151\">{EscapeXml(series[item].Label)}</text>");
            legendX += 110;
        }

        builder.AppendLine("</svg>");
        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string EscapeXml(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    // ---------------------------------------------------------------- helpers

    private static string Escape(string value) =>
        value.Contains(',', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
            ? '"' + value.Replace("\"", "\"\"", StringComparison.Ordinal) + '"'
            : value;

    private static void Write(string path, StringBuilder builder) =>
        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
}
