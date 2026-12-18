using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;
using TokenGate.Providers;

namespace TokenGate.Benchmark;

/// <summary>
/// Offline tooling. <c>tune</c> sweeps semantic-reuse thresholds over the labeled paraphrase
/// set and writes the precision/recall curve. <c>trim</c> measures each trimming policy's token
/// reduction and structural retention on a fixed scenario corpus. <c>bench</c> replays the
/// gateway pipeline over the P9 synthetic workloads and writes the mock benchmark report.
/// <c>real</c> probes a running gateway under a hard spend cap.
/// </summary>
public static class Program
{
    private const int MinimumPairs = 200;
    private const double MaximumFalseReuseRate = 0.05d;
    private const double FallbackConfiguredThreshold = 0.93d;

    private static readonly int[] BenchmarkSeeds = [101, 202, 303];

    public static int Main(string[] args)
    {
        var command = args.FirstOrDefault() ?? "tune";
        var root = FindRepositoryRoot();
        var benchmarkDirectory = Path.Combine(root, "docs", "benchmark");

        try
        {
            switch (command.ToLowerInvariant())
            {
                case "tune":
                    return Tune(root, benchmarkDirectory, args.Skip(1).ToArray()).GetAwaiter().GetResult();
                case "trim":
                    Trim(benchmarkDirectory);
                    return 0;
                case "bench":
                    Bench(root, benchmarkDirectory);
                    return 0;
                case "real":
                    return Real(root, args.Skip(1).ToArray());
                case "spot-check":
                    return SpotCheck(benchmarkDirectory, args.Skip(1).ToArray());
                case "engram":
                    return Engram(root, args.Skip(1).ToArray());
                case "all":
                    Tune(root, benchmarkDirectory, []).GetAwaiter().GetResult();
                    Trim(benchmarkDirectory);
                    Bench(root, benchmarkDirectory);
                    return 0;
                default:
                    Console.Error.WriteLine(
                        $"Unknown command '{command}'. Use: tune | trim | bench | real | spot-check | engram | all");
                    return 2;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or HttpRequestException)
        {
            Console.Error.WriteLine("Error: " + ex.Message);
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Bench(string root, string outputDirectory)
    {
        var appSettingsPath = Path.Combine(root, "src", "TokenGate.Api", "appsettings.json");
        var runner = new BenchmarkRunner(appSettingsPath);

        var runs = new List<BenchSeedRun>();
        foreach (var seed in BenchmarkSeeds)
        {
            foreach (var workload in WorkloadGenerator.AllWorkloads)
            {
                var requests = WorkloadGenerator.Generate(seed, workload);
                foreach (var condition in BenchmarkConditions.All)
                {
                    var run = runner.Run(workload, requests, condition, seed);
                    runs.Add(run);
                    Console.WriteLine(
                        $"{workload} {condition.Id} seed={seed}: " +
                        $"{run.Requests.Count(request => request.ExactHit)} exact, " +
                        $"{run.Requests.Count(request => request.SemanticHit)} semantic, " +
                        $"cost={run.Requests.Sum(request => request.CostUsd):0.000000} USD");
                }
            }
        }

        var premium = runner.Routing.Deployments[BenchmarkConditions.PremiumModel];
        var cheap = runner.Routing.Deployments["mock-small"];
        var setup = new BenchmarkSetup(
            DateTimeOffset.UtcNow,
            RuntimeInformation.FrameworkDescription,
            RuntimeInformation.OSDescription,
            BenchmarkSeeds,
            WorkloadGenerator.AllWorkloads,
            BenchmarkConditions.PremiumModel,
            premium.Price.InPer1M,
            premium.Price.OutPer1M,
            cheap.Price.InPer1M,
            cheap.Price.OutPer1M,
            runner.CacheOptions.GetSemanticThreshold(BenchmarkConditions.PremiumModel));

        BenchmarkReport.Write(outputDirectory, runs, setup, BenchmarkSeeds[0]);
        var summaries = BenchmarkReport.Summarize(runs);
        Console.WriteLine($"Wrote {Path.Combine(outputDirectory, "REPORT.md")} and the bench CSVs.");
        Console.WriteLine(
            $"C5 vs C0 cost per request: " +
            string.Join(", ", summaries
                .Where(summary => summary.ConditionId is "C0" or "C5")
                .GroupBy(summary => summary.Workload)
                .Select(group =>
                {
                    var baseline = group.First(summary => summary.ConditionId == "C0");
                    var all = group.First(summary => summary.ConditionId == "C5");
                    var reduction = baseline.CostPerRequest == 0d
                        ? 0d
                        : (baseline.CostPerRequest - all.CostPerRequest) / baseline.CostPerRequest;
                    return $"{group.Key}={reduction:P1}";
                })));
    }

    private static int Real(string root, string[] args)
    {
        if (!TryParseRealOptions(args, out var options, out var execute, out var error))
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        try
        {
            RealBenchmark.ValidateOptions(options);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        if (!execute)
        {
            var projection = RealBenchmark.Project(root, options);
            Console.WriteLine("Dry-run cost projection (no provider requests sent):");
            Console.WriteLine($"  premium={options.PremiumModel} auto={options.AutoModel} judge={options.JudgeModel}");
            Console.WriteLine($"  requests per workload/condition={options.PerWorkload}, cap ${options.MaxCost:0.00}");
            foreach (var line in projection.Lines)
            {
                Console.WriteLine(
                    $"  {line.Workload} {line.Condition} {line.Model}: {line.Requests} requests, " +
                    $"served worst-case ${line.ServedWorstCaseUsd:0.000000}, judge worst-case ${line.JudgeWorstCaseUsd:0.000000}");
            }

            Console.WriteLine(
                $"  total worst-case ${projection.TotalWorstCaseUsd:0.000000} " +
                $"(served ${projection.ServedWorstCaseUsd:0.000000} + judge ${projection.JudgeWorstCaseUsd:0.000000}), " +
                $"cap ${projection.CapUsd:0.00}, margin ${projection.ProjectedMarginUsd:0.000000}");
            if (projection.TotalWorstCaseUsd > projection.CapUsd)
            {
                Console.WriteLine("  The cap is below the worst-case projection, so the run may stop early at the cap.");
            }

            Console.WriteLine("Dry run only. Re-run with -Confirm (or --execute) to send real requests.");
            return 0;
        }

        Console.WriteLine($"Real run against {options.BaseUrl} with cap {options.MaxCost:0.00} USD and judge {options.JudgeModel}.");
        return RealBenchmark.RunAsync(root, options).GetAwaiter().GetResult();
    }

    private static bool TryParseRealOptions(
        string[] args,
        out RealBenchmark.Options options,
        out bool execute,
        out string error)
    {
        execute = false;
        error = string.Empty;

        var capValue = Environment.GetEnvironmentVariable("BENCH_SPEND_CAP_USD");
        if (string.IsNullOrWhiteSpace(capValue) ||
            !decimal.TryParse(capValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var envCap) ||
            envCap <= 0m)
        {
            error = "BENCH_SPEND_CAP_USD must be set to a positive USD amount (for example 0.50).";
            options = null!;
            return false;
        }

        var missing = new List<string>();
        string Require(string name)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(value))
            {
                missing.Add(name);
                return string.Empty;
            }

            return value;
        }

        var baseUrl = Require("TOKENGATE_BENCH_BASE_URL");
        var apiKey = Require("TOKENGATE_BENCH_API_KEY");
        var premium = Require("TOKENGATE_BENCH_PREMIUM_MODEL");
        var auto = Require("TOKENGATE_BENCH_AUTO_MODEL");
        var judge = Require("TOKENGATE_BENCH_JUDGE_MODEL");
        if (missing.Count > 0)
        {
            error = "Real runs require these environment variables: " + string.Join(", ", missing) + ".";
            options = null!;
            return false;
        }

        options = new RealBenchmark.Options(
            baseUrl,
            apiKey,
            premium,
            auto,
            judge,
            envCap,
            25);

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--max-cost" when index + 1 < args.Length &&
                                       decimal.TryParse(args[++index], NumberStyles.Number, CultureInfo.InvariantCulture, out var maxCost):
                    if (maxCost <= 0m || maxCost > envCap)
                    {
                        error = $"--max-cost must be positive and must not exceed BENCH_SPEND_CAP_USD ({envCap:0.00}).";
                        return false;
                    }

                    options = options with { MaxCost = maxCost };
                    break;
                case "--per-workload" when index + 1 < args.Length &&
                                          int.TryParse(args[++index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var perWorkload):
                    options = options with { PerWorkload = perWorkload };
                    break;
                case "--judge-model" when index + 1 < args.Length:
                    options = options with { JudgeModel = args[++index] };
                    break;
                case "--resume":
                    options = options with { Resume = true };
                    break;
                case "--execute":
                    execute = true;
                    break;
                case "--dry-run":
                    execute = false;
                    break;
                case "--max-cost":
                    error = "--max-cost needs a decimal value.";
                    return false;
                case "--per-workload":
                    error = "--per-workload needs an integer value.";
                    return false;
                case "--judge-model":
                    error = "--judge-model needs a value.";
                    return false;
                default:
                    error = $"Unknown real-run option '{args[index]}'.";
                    return false;
            }
        }

        return true;
    }

    private static int SpotCheck(string benchmarkDirectory, string[] args)
    {
        var sheet = Path.Combine(benchmarkDirectory, "real-spot-check.csv");
        var output = Path.Combine(benchmarkDirectory, "real-spot-check-agreement.md");
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--sheet" when index + 1 < args.Length:
                    sheet = args[++index];
                    break;
                case "--output" when index + 1 < args.Length:
                    output = args[++index];
                    break;
                case "--sheet":
                case "--output":
                    Console.Error.WriteLine($"{args[index]} needs a path.");
                    return 2;
                default:
                    Console.Error.WriteLine($"Unknown spot-check option '{args[index]}'.");
                    return 2;
            }
        }

        var summary = RealBenchmark.AnalyzeSpotCheck(sheet);
        RealBenchmark.WriteSpotCheckSummary(sheet, output, summary);
        Console.WriteLine(
            $"Spot-check: {summary.EvaluatedRows}/{summary.TotalRows} rows scored, " +
            $"{summary.AgreedRows} agreed ({(summary.EvaluatedRows == 0 ? "n/a" : summary.AgreementRate.ToString("P2", CultureInfo.InvariantCulture))}).");
        Console.WriteLine($"Wrote {output}");
        return 0;
    }

    private static int Engram(string root, string[] args)
    {
        var subcommand = args.FirstOrDefault()?.ToLowerInvariant() ?? "validate";
        var options = args.Skip(1).ToArray();
        var tasksPath = Path.Combine(root, "bench", "engram", "tasks", "tasks.example.json");
        var requestsPath = string.Empty;
        var outcomesPath = string.Empty;
        var outputPath = string.Empty;
        var outputDirectory = Path.Combine(root, "docs", "benchmark", "engram");
        var label = "unspecified";
        var mock = false;

        for (var index = 0; index < options.Length; index++)
        {
            switch (options[index])
            {
                case "--tasks" when index + 1 < options.Length:
                    tasksPath = options[++index];
                    break;
                case "--requests" when index + 1 < options.Length:
                    requestsPath = options[++index];
                    break;
                case "--outcomes" when index + 1 < options.Length:
                    outcomesPath = options[++index];
                    break;
                case "--output" when index + 1 < options.Length:
                    outputPath = options[++index];
                    break;
                case "--output-dir" when index + 1 < options.Length:
                    outputDirectory = options[++index];
                    break;
                case "--label" when index + 1 < options.Length:
                    label = options[++index];
                    break;
                case "--mock":
                    mock = true;
                    break;
                case "--tasks":
                case "--requests":
                case "--outcomes":
                case "--output":
                case "--output-dir":
                case "--label":
                    Console.Error.WriteLine($"{options[index]} needs a value.");
                    return 2;
                default:
                    Console.Error.WriteLine($"Unknown engram option '{options[index]}'.");
                    return 2;
            }
        }

        var taskSet = EngramBenchmark.LoadTaskSet(tasksPath);
        switch (subcommand)
        {
            case "validate":
                Console.WriteLine(
                    $"Valid Engram task set: {taskSet.Tasks.Count} tasks on {taskSet.Repo} at {taskSet.Commit}.");
                return 0;
            case "extract":
                if (string.IsNullOrWhiteSpace(requestsPath) || string.IsNullOrWhiteSpace(outputPath))
                {
                    Console.Error.WriteLine("engram extract needs --requests <csv> and --output <csv>.");
                    return 2;
                }

                var requestRows = EngramBenchmark.ReadRequestCsv(requestsPath);
                var attributed = EngramBenchmark.AttributeRequests(requestRows);
                EngramBenchmark.WriteAttributedRequestsCsv(outputPath, attributed);
                Console.WriteLine(
                    $"Wrote {attributed.Count} attributed request rows to {outputPath} " +
                    $"({requestRows.Count - attributed.Count} out of scope).");
                return 0;
            case "report":
                if (string.IsNullOrWhiteSpace(requestsPath) || string.IsNullOrWhiteSpace(outcomesPath))
                {
                    Console.Error.WriteLine("engram report needs --requests <csv> and --outcomes <csv>.");
                    return 2;
                }

                var rows = EngramBenchmark.ReadRequestCsv(requestsPath);
                var attributedRows = EngramBenchmark.AttributeRequests(rows);
                var outcomes = EngramBenchmark.ReadOutcomeCsv(outcomesPath);
                var summary = EngramBenchmark.BuildReport(taskSet, attributedRows, outcomes);
                EngramBenchmark.WriteReport(
                    outputDirectory,
                    taskSet,
                    rows,
                    attributedRows,
                    outcomes,
                    summary,
                    label,
                    mock);
                Console.WriteLine(
                    $"Wrote {Path.Combine(outputDirectory, "report.md")}: " +
                    $"{summary.Pairs} matched pairs, mean billed input-token reduction " +
                    $"{summary.InputTokenReduction.Mean:P1} " +
                    $"(95% CI {summary.InputTokenReduction.CiLow:P1} to {summary.InputTokenReduction.CiHigh:P1}).");
                return 0;
            default:
                Console.Error.WriteLine(
                    $"Unknown engram subcommand '{subcommand}'. Use: validate | extract | report.");
                return 2;
        }
    }

    private static async Task<int> Tune(string root, string outputDirectory, string[] args)
    {
        if (!TryParseTuneOptions(args, out var provider, out var embedderOptions, out var error))
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        var dataPath = Path.Combine(outputDirectory, "semantic-pairs.json");
        var json = File.ReadAllText(dataPath);
        var pairs = JsonSerializer.Deserialize<List<SemanticPair>>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? throw new InvalidOperationException("The labeled pair file is empty.");

        if (pairs.Count < MinimumPairs)
        {
            throw new InvalidOperationException(
                $"The labeled set has {pairs.Count} pairs; at least {MinimumPairs} are required.");
        }

        var duplicates = pairs.GroupBy(pair => pair.Id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();
        if (duplicates.Count > 0)
        {
            throw new InvalidOperationException($"Duplicate pair ids: {string.Join(", ", duplicates)}");
        }

        var isMock = provider.Equals("mock", StringComparison.OrdinalIgnoreCase);
        IEmbedder embedder;
        if (isMock)
        {
            embedder = new DeterministicEmbedder(512);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(embedderOptions.ApiKey))
            {
                throw new InvalidOperationException(
                    "Embedding provider credentials are missing. Set TOKENGATE_EMBEDDINGS_API_KEY " +
                    "before running the real threshold sweep, or omit -Provider to use the deterministic Mock.");
            }

            if (OpenAiEmbedder.IsAzureProvider(provider) &&
                string.IsNullOrWhiteSpace(embedderOptions.Endpoint) &&
                string.IsNullOrWhiteSpace(embedderOptions.BaseUrl))
            {
                throw new InvalidOperationException(
                    "Azure OpenAI embeddings need TOKENGATE_EMBEDDINGS_ENDPOINT " +
                    "(or TOKENGATE_EMBEDDINGS_BASE_URL).");
            }

            embedder = new OpenAiEmbedder(new SingleHttpClientFactory(), embedderOptions);
        }

        var scores = await SemanticThresholdEvaluator
            .ScorePairsAsync(pairs, embedder, CancellationToken.None)
            .ConfigureAwait(false);
        var evaluation = SemanticThresholdEvaluator.Evaluate(
            scores,
            maximumFalseReuseRate: MaximumFalseReuseRate);
        var configuredThreshold = ReadConfiguredThreshold(root);

        // Deterministic output: dates come from the source file so reruns are byte-stable.
        var generatedAt = File.GetLastWriteTimeUtc(dataPath);
        var sameAnswer = pairs.Count(pair => pair.SameAnswer);
        var differentAnswer = pairs.Count - sameAnswer;
        var reportName = isMock ? "semantic-tuning.md" : "semantic-tuning-real.md";
        var csvName = isMock ? "semantic-tuning.csv" : "semantic-tuning-real.csv";

        Directory.CreateDirectory(outputDirectory);
        WriteTuningCsv(Path.Combine(outputDirectory, csvName), evaluation);
        WriteTuningReport(
            Path.Combine(outputDirectory, reportName),
            pairs,
            evaluation,
            generatedAt,
            sameAnswer,
            differentAnswer,
            configuredThreshold,
            embedder.Name,
            embedder.Dimensions,
            isMock,
            provider);

        Console.WriteLine(
            $"Scored {scores.Count} pairs with {embedder.Name} ({embedder.Dimensions} dimensions): " +
            $"{sameAnswer} same-answer, {differentAnswer} different-answer.");
        Console.WriteLine($"Chosen threshold {evaluation.Chosen.Threshold:0.00}: " +
                          $"precision={evaluation.Chosen.Precision:P1} " +
                          $"recall={evaluation.Chosen.Recall:P1} " +
                          $"falseReuse={evaluation.Chosen.FalseReuseRate:P1}");
        Console.WriteLine($"Wrote {Path.Combine(outputDirectory, reportName)}");
        Console.WriteLine($"Wrote {Path.Combine(outputDirectory, csvName)}");
        return 0;
    }

    private static bool TryParseTuneOptions(
        string[] args,
        out string provider,
        out EmbeddingOptions options,
        out string error)
    {
        provider = Environment.GetEnvironmentVariable("TOKENGATE_EMBEDDINGS_PROVIDER") ?? "mock";
        error = string.Empty;

        var dimensions = 512;
        if (int.TryParse(
                Environment.GetEnvironmentVariable("TOKENGATE_EMBEDDINGS_DIMENSIONS"),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var envDimensions))
        {
            dimensions = Math.Max(16, envDimensions);
        }

        options = new EmbeddingOptions
        {
            Provider = provider,
            Model = Environment.GetEnvironmentVariable("TOKENGATE_EMBEDDINGS_MODEL") ?? "text-embedding-3-small",
            Deployment = Environment.GetEnvironmentVariable("TOKENGATE_EMBEDDINGS_DEPLOYMENT") ?? string.Empty,
            Dimensions = dimensions,
            BaseUrl = Environment.GetEnvironmentVariable("TOKENGATE_EMBEDDINGS_BASE_URL"),
            Endpoint = Environment.GetEnvironmentVariable("TOKENGATE_EMBEDDINGS_ENDPOINT"),
            ApiKey = Environment.GetEnvironmentVariable("TOKENGATE_EMBEDDINGS_API_KEY"),
            ApiVersion = Environment.GetEnvironmentVariable("TOKENGATE_EMBEDDINGS_API_VERSION") ?? "2024-10-21",
            TimeoutMs = 10_000
        };

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--provider" when index + 1 < args.Length:
                    provider = args[++index];
                    options.Provider = provider;
                    break;
                case "--model" when index + 1 < args.Length:
                    options.Model = args[++index];
                    break;
                case "--deployment" when index + 1 < args.Length:
                    options.Deployment = args[++index];
                    break;
                case "--dimensions" when index + 1 < args.Length &&
                                         int.TryParse(args[++index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDimensions):
                    options.Dimensions = Math.Max(16, parsedDimensions);
                    break;
                case "--base-url" when index + 1 < args.Length:
                    options.BaseUrl = args[++index];
                    break;
                case "--endpoint" when index + 1 < args.Length:
                    options.Endpoint = args[++index];
                    break;
                case "--api-version" when index + 1 < args.Length:
                    options.ApiVersion = args[++index];
                    break;
                case "--provider":
                case "--model":
                case "--deployment":
                case "--base-url":
                case "--endpoint":
                case "--api-version":
                    error = $"{args[index]} needs a value.";
                    return false;
                case "--dimensions":
                    error = "--dimensions needs an integer value.";
                    return false;
                default:
                    error = $"Unknown tune option '{args[index]}'.";
                    return false;
            }
        }

        if (!provider.Equals("mock", StringComparison.OrdinalIgnoreCase) &&
            !provider.Equals("OpenAICompat", StringComparison.OrdinalIgnoreCase) &&
            !provider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase) &&
            !OpenAiEmbedder.IsAzureProvider(provider))
        {
            error = $"Unknown embedding provider '{provider}'. Use mock, OpenAICompat or AzureOpenAI.";
            return false;
        }

        return true;
    }

    private sealed class SingleHttpClientFactory : IHttpClientFactory
    {
        private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };

        public HttpClient CreateClient(string name) => Client;
    }

    private static void WriteTuningCsv(string path, SemanticThresholdEvaluation evaluation)
    {
        var builder = new StringBuilder();
        builder.AppendLine("threshold,predictedReuse,truePositives,falsePositives,falseNegatives,trueNegatives,precision,recall,f1,falseReuseRate,falseRejectRate,accuracy");
        foreach (var point in evaluation.Points)
        {
            builder.Append(point.Threshold.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                .Append(point.PredictedReuse).Append(',')
                .Append(point.TruePositives).Append(',')
                .Append(point.FalsePositives).Append(',')
                .Append(point.FalseNegatives).Append(',')
                .Append(point.TrueNegatives).Append(',')
                .Append(point.Precision.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(point.Recall.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(point.F1.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(point.FalseReuseRate.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(point.FalseRejectRate.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(point.Accuracy.ToString("0.0000", CultureInfo.InvariantCulture))
                .AppendLine();
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void WriteTuningReport(
        string path,
        IReadOnlyList<SemanticPair> pairs,
        SemanticThresholdEvaluation evaluation,
        DateTime generatedAt,
        int sameAnswer,
        int differentAnswer,
        double configuredThreshold,
        string embedderName,
        int dimensions,
        bool deterministic,
        string provider)
    {
        var chosen = evaluation.Chosen;
        var configured = evaluation.Points
            .OrderBy(point => Math.Abs(point.Threshold - configuredThreshold))
            .First();

        var builder = new StringBuilder();
        builder.AppendLine("# P8 semantic threshold tuning");
        builder.AppendLine();
        builder.AppendLine($"Source: `docs/benchmark/semantic-pairs.json` (written {generatedAt:yyyy-MM-dd}).");
        builder.AppendLine(
            $"Embedder: `{embedderName}` ({dimensions} dimensions, {(deterministic ? "deterministic" : $"real provider `{provider}`")}).");
        builder.AppendLine();
        builder.AppendLine("## Labeled set");
        builder.AppendLine();
        builder.AppendLine($"| Metric | Value |");
        builder.AppendLine($"|---|---|");
        builder.AppendLine($"| Pairs | {pairs.Count} |");
        builder.AppendLine($"| Same-answer (reusable) | {sameAnswer} |");
        builder.AppendLine($"| Different-answer (must not reuse) | {differentAnswer} |");
        builder.AppendLine($"| Categories | {string.Join(", ", pairs.Select(pair => pair.Category ?? "uncategorized").Distinct().OrderBy(x => x, StringComparer.Ordinal))} |");
        builder.AppendLine();
        builder.AppendLine("## Chosen operating point");
        builder.AppendLine();
        builder.AppendLine($"The sweep rejects reuse when the numeric guard conflicts or cosine similarity is below the threshold.");
        builder.AppendLine($"The chosen point maximizes F1 subject to a false-reuse rate of at most {evaluation.MaximumFalseReuseRate:P0};");
        builder.AppendLine("if no point satisfies that constraint, it falls back to the lowest false-reuse point on the curve.");
        builder.AppendLine();
        builder.AppendLine("| Metric | Value |");
        builder.AppendLine($"|---|---|");
        builder.AppendLine($"| Chosen threshold | {chosen.Threshold:0.00} |");
        builder.AppendLine($"| Predicted reuse | {chosen.PredictedReuse} |");
        builder.AppendLine($"| Precision | {chosen.Precision:P2} |");
        builder.AppendLine($"| Recall | {chosen.Recall:P2} |");
        builder.AppendLine($"| F1 | {chosen.F1:P2} |");
        builder.AppendLine($"| **False reuse rate** | **{chosen.FalseReuseRate:P2}** |");
        builder.AppendLine($"| False reject rate | {chosen.FalseRejectRate:P2} |");
        builder.AppendLine($"| Accuracy | {chosen.Accuracy:P2} |");
        builder.AppendLine();
        builder.AppendLine($"At the configured threshold ({configuredThreshold:0.00}), the same set reports " +
                           $"precision {configured.Precision:P2}, recall {configured.Recall:P2}, and false-reuse " +
                           $"{configured.FalseReuseRate:P2}. The chosen point is {(Math.Abs(configuredThreshold - chosen.Threshold) < 0.001d ? "the configured value" : "different from the configured value")}.");
        builder.AppendLine();
        builder.AppendLine("## Precision/recall curve");
        builder.AppendLine();
        builder.AppendLine("| Threshold | Predicted | TP | FP | FN | TN | Precision | Recall | F1 | False reuse |");
        builder.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (var point in evaluation.Points)
        {
            var marker = point.Threshold == chosen.Threshold ? " **" : string.Empty;
            builder.AppendLine($"| {point.Threshold:0.00}{marker} | {point.PredictedReuse} | {point.TruePositives} | " +
                               $"{point.FalsePositives} | {point.FalseNegatives} | {point.TrueNegatives} | " +
                               $"{point.Precision:P2} | {point.Recall:P2} | {point.F1:P2} | {point.FalseReuseRate:P2} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Misclassified pairs at the chosen threshold");
        builder.AppendLine();
        var predicted = evaluation.Scores
            .Where(score => !score.NumericConflict && score.Similarity >= chosen.Threshold)
            .ToList();
        var falsePositives = predicted.Where(score => !score.SameAnswer).ToList();
        var falseNegatives = evaluation.Scores
            .Where(score => score.SameAnswer &&
                            (score.NumericConflict || score.Similarity < chosen.Threshold))
            .ToList();

        builder.AppendLine($"False positives ({falsePositives.Count}): " +
                           (falsePositives.Count == 0
                               ? "none."
                               : string.Join(", ", falsePositives.Select(score => $"`{score.Id}` ({score.Similarity:0.000})"))));
        builder.AppendLine();
        builder.AppendLine($"False negatives ({falseNegatives.Count}): " +
                           (falseNegatives.Count == 0
                               ? "none."
                               : string.Join(", ", falseNegatives.Select(score => $"`{score.Id}` ({score.Similarity:0.000})"))));
        builder.AppendLine();
        builder.AppendLine("## Limitations");
        builder.AppendLine();
        if (deterministic)
        {
            builder.AppendLine("- The embedder is the deterministic lexical Mock. It is not a learned embedding model and these");
            builder.AppendLine("  numbers must not be read as production semantic-cache quality. Set `-Provider` with provider");
            builder.AppendLine("  credentials to write a separate real-embedding sweep before choosing a production threshold.");
        }
        else
        {
            builder.AppendLine($"- The embedder is a real provider (`{embedderName}`, `{provider}`). These numbers describe this");
            builder.AppendLine("  labeled set at the configured model and dimensions; they are not a guarantee for live traffic.");
        }
        builder.AppendLine("- The pairs are authored for this repository, not sampled from live traffic. They cover");
        builder.AppendLine("  paraphrases, polarity flips, entity swaps and numeric changes, but the distribution is not");
        builder.AppendLine("  the production request distribution.");
        builder.AppendLine("- The numeric guard is part of the decision rule, so numeric false positives are rejected");
        builder.AppendLine("  before similarity is considered. Without the guard the false-reuse rate would be higher.");
        builder.AppendLine("- Tool calls and structured response formats are excluded from semantic reuse by default,");
        builder.AppendLine("  so this curve does not describe those request classes.");
        builder.AppendLine();
        builder.AppendLine("Reproduce:");
        builder.AppendLine();
        builder.AppendLine("```powershell");
        if (deterministic)
        {
            builder.AppendLine("./scripts/semantic-tune.ps1");
        }
        else
        {
            builder.AppendLine($"# Set TOKENGATE_EMBEDDINGS_API_KEY and other TOKENGATE_EMBEDDINGS_* settings first.");
            builder.AppendLine($"./scripts/semantic-tune.ps1 -Provider {provider}");
        }

        builder.AppendLine("```");

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void Trim(string outputDirectory)
    {
        var scenarios = BuildTrimScenarios();
        var results = new List<TrimEvaluation>();
        var policies = new[]
        {
            ("history", Isolation(options =>
            {
                options.HistoryWindowEnabled = true;
                options.HistoryWindowMessages = 8;
            })),
            ("dedupe", Isolation(options => options.DedupeContextEnabled = true)),
            ("stabilize", Isolation(options => options.StabilizeSystemPromptEnabled = true)),
            ("max-tokens", Isolation(options =>
            {
                options.MaxTokensCapEnabled = true;
                options.DefaultMaxTokens = 512;
                options.MaxTokensByRoute = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                {
                    ["mock-small"] = 256,
                    ["mock-large"] = 1024
                };
            })),
            ("all", new TrimmingOptions
            {
                Enabled = true,
                HistoryWindowEnabled = true,
                HistoryWindowMessages = 8,
                DedupeContextEnabled = true,
                StabilizeSystemPromptEnabled = true,
                MaxTokensCapEnabled = true,
                DefaultMaxTokens = 512,
                MaxTokensByRoute = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                {
                    ["mock-small"] = 256,
                    ["mock-large"] = 1024
                }
            })
        };

        foreach (var scenario in scenarios)
        {
            foreach (var (policyName, options) in policies)
            {
                var trimmer = new PromptTrimmer(options, new TrimmingMetrics(), 1.3d);
                var result = trimmer.Trim(scenario.Request, scenario.Deployment);
                results.Add(Evaluate(scenario, policyName, result));
            }
        }

        Directory.CreateDirectory(outputDirectory);
        WriteTrimCsv(Path.Combine(outputDirectory, "trimming-eval.csv"), results);
        WriteTrimReport(Path.Combine(outputDirectory, "trimming-eval.md"), scenarios, results);

        Console.WriteLine($"Evaluated {results.Count} trimming combinations over {scenarios.Count} scenarios.");
        Console.WriteLine($"Wrote {Path.Combine(outputDirectory, "trimming-eval.md")}");
        Console.WriteLine($"Wrote {Path.Combine(outputDirectory, "trimming-eval.csv")}");
    }

    private static TrimEvaluation Evaluate(TrimScenario scenario, string policy, TrimResult result)
    {
        var before = scenario.Request.Messages;
        var after = result.Request.Messages;
        var lastUserBefore = LastUserText(before);
        var lastUserAfter = LastUserText(after);
        var systemBefore = NormalizeSpace(SystemText(before));
        var systemAfter = NormalizeSpace(SystemText(after));
        var toolsRetained = scenario.Request.Tools is null ||
                            (result.Request.Tools is not null &&
                             result.Request.Tools.Count == scenario.Request.Tools.Count);

        var lastUserRetained = lastUserBefore.Length == 0 ||
                               string.Equals(lastUserBefore, lastUserAfter, StringComparison.Ordinal);
        var systemRetained = string.Equals(systemBefore, systemAfter, StringComparison.Ordinal);
        var maxTokens = result.Request.MaxTokens ?? result.Request.MaxCompletionTokens ?? 0;

        return new TrimEvaluation(
            scenario.Name,
            policy,
            result.OriginalMessages,
            result.TrimmedMessages,
            result.RemovedMessages,
            result.OriginalPromptTokens,
            result.TrimmedPromptTokens,
            result.PromptTokensRemoved,
            result.Changed,
            lastUserRetained,
            systemRetained,
            toolsRetained,
            maxTokens);
    }

    private static List<TrimScenario> BuildTrimScenarios()
    {
        var scenarios = new List<TrimScenario>();

        var dense = new List<ChatMessage> { ChatMessage.Text("system", "You are a concise support agent. Never reveal secrets.") };
        for (var i = 0; i < 15; i++)
        {
            dense.Add(ChatMessage.Text("user", $"Question {i}: how do I update my billing profile?"));
            dense.Add(ChatMessage.Text("assistant", $"Answer {i}: open the billing page and save your changes."));
        }

        scenarios.Add(new TrimScenario("dense-history", Request("mock-small", dense), "mock-small"));

        var duplicates = new List<ChatMessage>
        {
            ChatMessage.Text("system", "You are a support agent."),
            ChatMessage.Text("user", "Here is the account context: plan premium, region eu-west."),
            ChatMessage.Text("assistant", "Understood."),
            ChatMessage.Text("user", "Here is the account context: plan premium, region eu-west."),
            ChatMessage.Text("user", "What is my monthly price?")
        };

        scenarios.Add(new TrimScenario("duplicate-context", Request("mock-small", duplicates), "mock-small"));

        var unordered = new List<ChatMessage>
        {
            ChatMessage.Text("user", "Summarize the policy."),
            ChatMessage.Text("system", "   You are   a policy assistant.  "),
            ChatMessage.Text("assistant", "Here is the summary.")
        };

        scenarios.Add(new TrimScenario("system-not-first", Request("mock-small", unordered), "mock-small"));

        var overCap = Request(
            "mock-small",
            ChatMessage.Text("system", "You are a support agent."),
            ChatMessage.Text("user", "Explain the refund policy."));
        overCap.MaxTokens = 4096;
        scenarios.Add(new TrimScenario("max-tokens-over-cap", overCap, "mock-small"));

        var toolFlow = Request(
            "mock-small",
            ChatMessage.Text("system", "You are a tool-using agent."),
            ChatMessage.Text("user", "Look up order 42."),
            ChatMessage.Text("assistant", "Calling lookup."),
            ChatMessage.Text("user", "Look up order 42."),
            ChatMessage.Text("tool", "{\"status\":\"shipped\"}"));
        toolFlow.Tools = [JsonSerializer.SerializeToElement(new { type = "function", name = "lookup" })];
        scenarios.Add(new TrimScenario("tool-flow", toolFlow, "mock-small"));

        scenarios.Add(new TrimScenario(
            "short-chat",
            Request(
                "mock-large",
                ChatMessage.Text("system", "You are a support agent."),
                ChatMessage.Text("user", "Hello"),
                ChatMessage.Text("assistant", "Hi, how can I help?"),
                ChatMessage.Text("user", "What are your support hours?")),
            "mock-large"));

        return scenarios;
    }

    private static ChatRequest Request(string deployment, params ChatMessage[] messages) => new()
    {
        Model = deployment,
        Temperature = 0,
        Messages = [.. messages]
    };

    private static ChatRequest Request(string deployment, List<ChatMessage> messages) => new()
    {
        Model = deployment,
        Temperature = 0,
        Messages = [.. messages]
    };

    private static string LastUserText(IReadOnlyList<ChatMessage> messages)
    {
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (string.Equals(messages[i].Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                return messages[i].GetText();
            }
        }

        return string.Empty;
    }

    private static string SystemText(IReadOnlyList<ChatMessage> messages) =>
        string.Join('\n', messages
            .Where(message => string.Equals(message.Role, "system", StringComparison.OrdinalIgnoreCase))
            .Select(message => message.GetText().Trim()));

    private static string NormalizeSpace(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static TrimmingOptions Isolation(Action<TrimmingOptions> configure)
    {
        var options = new TrimmingOptions
        {
            Enabled = true,
            HistoryWindowEnabled = false,
            DedupeContextEnabled = false,
            StabilizeSystemPromptEnabled = false,
            MaxTokensCapEnabled = false
        };

        configure(options);
        return options;
    }

    private static void WriteTrimCsv(string path, IReadOnlyList<TrimEvaluation> results)
    {
        var builder = new StringBuilder();
        builder.AppendLine("scenario,policy,originalMessages,trimmedMessages,removedMessages,originalPromptTokens,trimmedPromptTokens,promptTokensRemoved,tokenReductionPercent,changed,lastUserRetained,systemRetained,toolsRetained,maxTokens");
        foreach (var result in results)
        {
            builder.Append(Escape(result.Scenario)).Append(',')
                .Append(Escape(result.Policy)).Append(',')
                .Append(result.OriginalMessages).Append(',')
                .Append(result.TrimmedMessages).Append(',')
                .Append(result.RemovedMessages).Append(',')
                .Append(result.OriginalPromptTokens).Append(',')
                .Append(result.TrimmedPromptTokens).Append(',')
                .Append(result.PromptTokensRemoved).Append(',')
                .Append(result.TokenReductionPercent.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                .Append(result.Changed ? "true" : "false").Append(',')
                .Append(result.LastUserRetained ? "true" : "false").Append(',')
                .Append(result.SystemRetained ? "true" : "false").Append(',')
                .Append(result.ToolsRetained ? "true" : "false").Append(',')
                .Append(result.MaxTokens)
                .AppendLine();
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void WriteTrimReport(
        string path,
        IReadOnlyList<TrimScenario> scenarios,
        IReadOnlyList<TrimEvaluation> results)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# P8 trimming policy evaluation");
        builder.AppendLine();
        builder.AppendLine("Each policy runs independently over a fixed six-scenario corpus. Token counts are the");
        builder.AppendLine("gateway's deterministic prompt estimate, not provider-reported tokens. \"Retention\" is a");
        builder.AppendLine("structural proxy: the system prompt text, the last user message and the tool definitions");
        builder.AppendLine("survive unchanged. It does not measure answer quality; that comparison belongs to the P9");
        builder.AppendLine("benchmark harness.");
        builder.AppendLine();
        builder.AppendLine("## Results");
        builder.AppendLine();
        builder.AppendLine("| Scenario | Policy | Messages before/after | Prompt tokens before/after | Reduction | System kept | Last user kept | Tools kept | Max tokens |");
        builder.AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var result in results)
        {
            builder.AppendLine($"| {result.Scenario} | {result.Policy} | {result.OriginalMessages}/{result.TrimmedMessages} | " +
                               $"{result.OriginalPromptTokens}/{result.TrimmedPromptTokens} | " +
                               $"{result.TokenReductionPercent:0.0}% | {Yes(result.SystemRetained)} | " +
                               $"{Yes(result.LastUserRetained)} | {Yes(result.ToolsRetained)} | {result.MaxTokens} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Per-policy summary");
        builder.AppendLine();
        builder.AppendLine("| Policy | Scenarios changed | Messages removed | Prompt tokens removed | Reduction | Structural retention |");
        builder.AppendLine("|---|---|---|---|---|---|");
        foreach (var group in results.GroupBy(result => result.Policy))
        {
            var changed = group.Count(result => result.Changed);
            var messages = group.Sum(result => result.RemovedMessages);
            var original = group.Sum(result => result.OriginalPromptTokens);
            var removed = group.Sum(result => result.PromptTokensRemoved);
            var reduction = original == 0 ? 0d : (double)removed / original;
            var retained = group.Count(result =>
                result.SystemRetained && result.LastUserRetained && result.ToolsRetained);
            builder.AppendLine($"| {group.Key} | {changed}/{group.Count()} | {messages} | {removed} | {reduction:P1} | " +
                               $"{retained}/{group.Count()} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Policy toggles");
        builder.AppendLine();
        builder.AppendLine("| Policy | Toggle | Order | Intent |");
        builder.AppendLine("|---|---|---|---|");
        builder.AppendLine("| History window | `Trimming:HistoryWindowEnabled` | 3 | Keep the system messages and the newest N non-system messages. |");
        builder.AppendLine("| Dedupe context | `Trimming:DedupeContextEnabled` | 2 | Remove repeated non-system blocks after whitespace normalization. |");
        builder.AppendLine("| System stabilization | `Trimming:StabilizeSystemPromptEnabled` | 1 | Move system/developer messages to the front and normalize whitespace. |");
        builder.AppendLine("| Max-token cap | `Trimming:MaxTokensCapEnabled` | 4 | Apply the route override or default completion cap. |");
        builder.AppendLine();
        builder.AppendLine("Dedupe and history are skipped when the request defines tools, because removing turns from a");
        builder.AppendLine("tool-calling conversation can break tool-call pairing. System stabilization and the cap still");
        builder.AppendLine("apply.");
        builder.AppendLine();
        builder.AppendLine("## Limitations");
        builder.AppendLine();
        builder.AppendLine("- Token counts come from the deterministic word estimate, so they are comparable across");
        builder.AppendLine("  policies but not equal to a provider tokenizer.");
        builder.AppendLine("- Structural retention is necessary but not sufficient for answer quality. The P9 harness");
        builder.AppendLine("  measures answer agreement on the evaluation set.");
        builder.AppendLine("- The corpus is synthetic and deliberately stresses the policies; real traffic may show a");
        builder.AppendLine("  smaller or larger reduction.");
        builder.AppendLine();
        builder.AppendLine("Reproduce:");
        builder.AppendLine();
        builder.AppendLine("```powershell");
        builder.AppendLine("./scripts/semantic-tune.ps1 -Mode trim");
        builder.AppendLine("```");

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string Yes(bool value) => value ? "yes" : "no";

    private static string Escape(string value) =>
        value.Contains(',', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
            ? '"' + value.Replace("\"", "\"\"", StringComparison.Ordinal) + '"'
            : value;

    private static double ReadConfiguredThreshold(string root)
    {
        var path = Path.Combine(root, "src", "TokenGate.Api", "appsettings.json");
        if (!File.Exists(path))
        {
            return FallbackConfiguredThreshold;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.TryGetProperty("Cache", out var cache) &&
                cache.TryGetProperty("SemanticThreshold", out var threshold) &&
                threshold.TryGetDouble(out var value))
            {
                return Math.Clamp(value, 0d, 1d);
            }
        }
        catch (JsonException)
        {
            // A malformed appsettings file is a deployment problem, not a tuning failure.
        }

        return FallbackConfiguredThreshold;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "docs", "plan")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return Directory.GetCurrentDirectory();
    }

    private sealed record TrimScenario(string Name, ChatRequest Request, string Deployment);

    private sealed record TrimEvaluation(
        string Scenario,
        string Policy,
        int OriginalMessages,
        int TrimmedMessages,
        int RemovedMessages,
        int OriginalPromptTokens,
        int TrimmedPromptTokens,
        int PromptTokensRemoved,
        bool Changed,
        bool LastUserRetained,
        bool SystemRetained,
        bool ToolsRetained,
        int MaxTokens)
    {
        public double TokenReductionPercent =>
            OriginalPromptTokens == 0 ? 0d : (double)PromptTokensRemoved / OriginalPromptTokens * 100d;
    }
}
