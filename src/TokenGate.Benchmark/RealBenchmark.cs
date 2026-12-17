using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TokenGate.Core.Models;
using TokenGate.Core.Tokens;
using TokenGate.Evaluation.Evaluation;

namespace TokenGate.Benchmark;

/// <summary>
/// A hard, pre-flight spend cap. A request is only sent when its worst-case estimated cost still
/// fits under the limit, so the cap cannot be exceeded even when a response uses more tokens than
/// expected. Actual cost is charged afterwards; the difference is refunded if the estimate was
/// conservative.
/// </summary>
public sealed class SpendCap
{
    public SpendCap(decimal limit, decimal alreadySpent = 0m)
    {
        if (limit <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The spend cap must be positive.");
        }

        if (alreadySpent < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(alreadySpent), alreadySpent, "Prior spend cannot be negative.");
        }

        Limit = limit;
        Spent = Math.Min(limit, alreadySpent);
    }

    public decimal Limit { get; }

    public decimal Spent { get; private set; }

    public bool IsExhausted => Spent >= Limit;

    public decimal Remaining => Math.Max(0m, Limit - Spent);

    public bool CanAfford(decimal worstCaseCost) => Spent + Math.Max(0m, worstCaseCost) <= Limit;

    /// <summary>Charges actual cost. Returns false when the cap was already reached.</summary>
    public bool Charge(decimal actualCost)
    {
        if (Spent >= Limit)
        {
            return false;
        }

        Spent = Math.Min(Limit, Spent + Math.Max(0m, actualCost));
        return true;
    }
}

/// <summary>One real run row, written as CSV when real credentials are available.</summary>
public sealed record RealRunRow(
    string Workload,
    string Condition,
    int Index,
    string Model,
    string Status,
    int PromptTokens,
    int CompletionTokens,
    decimal CostUsd,
    string JudgeModel,
    string JudgeStatus,
    int? JudgeCorrectness,
    int? JudgeHelpfulness,
    int? JudgeGroundedness,
    decimal JudgeCostUsd,
    decimal SpentUsd);

/// <summary>One successful response retained for the human spot-check sheet.</summary>
public sealed record RealObservation(
    string Workload,
    string Condition,
    int Index,
    string Model,
    string Prompt,
    string Response,
    string JudgeModel,
    string JudgeStatus,
    int? JudgeCorrectness,
    int? JudgeHelpfulness,
    int? JudgeGroundedness);

/// <summary>One projected workload/condition line for a dry run.</summary>
public sealed record RealProjectionLine(
    string Workload,
    string Condition,
    string Model,
    int Requests,
    decimal ServedWorstCaseUsd,
    decimal JudgeWorstCaseUsd);

/// <summary>Worst-case cost projection printed before a real run spends anything.</summary>
public sealed record RealProjection(
    string PremiumModel,
    string AutoModel,
    string JudgeModel,
    decimal CapUsd,
    int PerWorkload,
    IReadOnlyList<RealProjectionLine> Lines)
{
    public decimal ServedWorstCaseUsd => Lines.Sum(line => line.ServedWorstCaseUsd);

    public decimal JudgeWorstCaseUsd => Lines.Sum(line => line.JudgeWorstCaseUsd);

    public decimal TotalWorstCaseUsd => ServedWorstCaseUsd + JudgeWorstCaseUsd;

    public decimal ProjectedMarginUsd => CapUsd - TotalWorstCaseUsd;
}

/// <summary>Summary of human spot-check agreement for a completed real run.</summary>
public sealed record SpotCheckSummary(
    string SheetPath,
    int TotalRows,
    int EvaluatedRows,
    int AgreedRows,
    double AgreementRate,
    double? MeanAbsoluteCorrectnessDifference,
    double? MeanAbsoluteHelpfulnessDifference,
    double? MeanAbsoluteGroundednessDifference);

/// <summary>
/// A capped real-model probe against a running gateway. It is a small, honest smoke run rather
/// than a full benchmark: the gateway's own condition configuration is deployment state, so the
/// probe varies only the model alias and the cache directive. Every successful answer is also
/// judged through the gateway with a distinct judge deployment, and up to 50 responses are
/// exported as a human spot-check sheet. Rows are written after each request so an interrupted
/// run can be resumed without paying for completed rows again.
/// </summary>
public static class RealBenchmark
{
    private const int JudgeMaxOutputTokens = 400;
    private const int SpotCheckLimit = 50;

    public sealed record Options(
        string BaseUrl,
        string ApiKey,
        string PremiumModel,
        string AutoModel,
        string JudgeModel,
        decimal MaxCost,
        int PerWorkload,
        int MaxOutputTokens = 128,
        bool Resume = false,
        string? OutputDirectory = null);

    public static void ValidateOptions(Options options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxCost <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxCost, "The spend cap must be positive.");
        }

        if (options.PerWorkload <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.PerWorkload, "Per-workload count must be positive.");
        }

        if (options.MaxOutputTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxOutputTokens, "Max output tokens must be positive.");
        }

        if (string.IsNullOrWhiteSpace(options.JudgeModel))
        {
            throw new InvalidOperationException("A judge model is required for a real run.");
        }

        if (string.Equals(options.JudgeModel, options.PremiumModel, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(options.JudgeModel, options.AutoModel, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The judge model must be distinct from the served models (premium and auto). Use a separate deployment.");
        }
    }

    /// <summary>
    /// Computes the worst-case spend projection without sending a provider request. The cap is
    /// still enforced request-by-request when the run executes.
    /// </summary>
    public static RealProjection Project(string root, Options options)
    {
        ValidateOptions(options);
        var pricing = LoadPricing(Path.Combine(root, "src", "TokenGate.Api", "appsettings.json"));
        var resolved = new PriceResolver(pricing.Prices, pricing.Routing);

        var premiumPrice = resolved.ResolveWorstCase(options.PremiumModel);
        var autoPrice = resolved.ResolveWorstCase(options.AutoModel);
        var judgePrice = resolved.ResolveWorstCase(options.JudgeModel);

        var lines = new List<RealProjectionLine>();
        foreach (var workload in WorkloadGenerator.AllWorkloads)
        {
            var requests = WorkloadGenerator.Generate(2026, workload)
                .Take(options.PerWorkload)
                .ToList();
            foreach (var (condition, model, price) in new[]
                     {
                         ("C0", options.PremiumModel, premiumPrice),
                         ("C5", options.AutoModel, autoPrice)
                     })
            {
                decimal served = 0m;
                decimal judge = 0m;
                foreach (var bench in requests)
                {
                    var request = bench.Request;
                    request.Model = model;
                    request.MaxTokens = options.MaxOutputTokens;
                    served += WorstCaseChatCost(request, price, options.MaxOutputTokens);
                    judge += WorstCaseJudgeCost(request, options.JudgeModel, judgePrice, options.MaxOutputTokens);
                }

                lines.Add(new RealProjectionLine(
                    workload,
                    condition,
                    model,
                    requests.Count,
                    served,
                    judge));
            }
        }

        return new RealProjection(
            options.PremiumModel,
            options.AutoModel,
            options.JudgeModel,
            options.MaxCost,
            options.PerWorkload,
            lines);
    }

    public static async Task<int> RunAsync(
        string root,
        Options options,
        HttpClient? httpClient = null,
        TextWriter? console = null,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        if (string.IsNullOrWhiteSpace(options.BaseUrl))
        {
            throw new InvalidOperationException("The gateway base URL is required.");
        }

        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new InvalidOperationException("The gateway API key is required.");
        }

        console ??= Console.Out;
        var pricing = LoadPricing(Path.Combine(root, "src", "TokenGate.Api", "appsettings.json"));
        var resolver = new PriceResolver(pricing.Prices, pricing.Routing);
        var premiumPrice = resolver.ResolveWorstCase(options.PremiumModel);
        var autoPrice = resolver.ResolveWorstCase(options.AutoModel);
        var judgePrice = resolver.ResolveWorstCase(options.JudgeModel);

        var outputDirectory = options.OutputDirectory ?? Path.Combine(root, "docs", "benchmark");
        Directory.CreateDirectory(outputDirectory);
        var runCsvPath = Path.Combine(outputDirectory, "real-run.csv");
        var observationsPath = Path.Combine(outputDirectory, "real-observations.jsonl");
        var spotCheckPath = Path.Combine(outputDirectory, "real-spot-check.csv");

        var previousRows = options.Resume ? ReadCsv(runCsvPath) : [];
        var completed = new Dictionary<string, RealRunRow>(StringComparer.Ordinal);
        decimal priorSpent = 0m;
        foreach (var row in previousRows)
        {
            priorSpent = Math.Max(priorSpent, row.SpentUsd);
            if (string.Equals(row.Status, "ok", StringComparison.Ordinal))
            {
                completed[Key(row.Workload, row.Condition, row.Index)] = row;
            }
        }

        var observations = options.Resume ? ReadObservations(observationsPath) : [];
        var cap = new SpendCap(options.MaxCost, priorSpent);
        var rows = completed.Values
            .OrderBy(row => WorkloadOrder(row.Workload))
            .ThenBy(row => row.Condition, StringComparer.Ordinal)
            .ThenBy(row => row.Index)
            .ToList();

        var client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        var previousAuthorization = client.DefaultRequestHeaders.Authorization;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);

        try
        {
            var stoppedAtCap = false;
            foreach (var workload in WorkloadGenerator.AllWorkloads)
            {
                var requests = WorkloadGenerator.Generate(2026, workload)
                    .Take(options.PerWorkload)
                    .ToList();
                foreach (var (condition, model, price) in new[]
                         {
                             ("C0", options.PremiumModel, premiumPrice),
                             ("C5", options.AutoModel, autoPrice)
                         })
                {
                    foreach (var bench in requests)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var key = Key(workload, condition, bench.Index);
                        if (completed.ContainsKey(key))
                        {
                            continue;
                        }

                        var request = bench.Request;
                        request.Model = model;
                        request.MaxTokens = options.MaxOutputTokens;
                        var promptEstimate = TokenEstimator.EstimatePrompt(request);
                        var servedWorst = (promptEstimate / 1_000_000m * price.InPer1M) +
                                          (options.MaxOutputTokens / 1_000_000m * price.OutPer1M);
                        var judgeWorst = WorstCaseJudgeCost(
                            request,
                            options.JudgeModel,
                            judgePrice,
                            options.MaxOutputTokens);

                        if (!cap.CanAfford(servedWorst + judgeWorst))
                        {
                            rows.Add(new RealRunRow(
                                workload,
                                condition,
                                bench.Index,
                                model,
                                "cap-reached",
                                0,
                                0,
                                0m,
                                options.JudgeModel,
                                "cap-reached",
                                null,
                                null,
                                null,
                                0m,
                                cap.Spent));
                            stoppedAtCap = true;
                            console.WriteLine(
                                $"Spend cap {cap.Limit:0.00} USD reached after {cap.Spent:0.0000} USD; " +
                                $"stopped before {workload} {condition} #{bench.Index}.");
                            break;
                        }

                        var served = await SendChatAsync(
                            client,
                            options.BaseUrl,
                            request,
                            cacheDirective: condition == "C0" ? "bypass" : null,
                            cancellationToken).ConfigureAwait(false);

                        if (served.Status != "ok")
                        {
                            var failedRow = new RealRunRow(
                                workload,
                                condition,
                                bench.Index,
                                model,
                                served.Status,
                                served.UsagePromptTokens ?? 0,
                                served.UsageCompletionTokens ?? 0,
                                0m,
                                options.JudgeModel,
                                "not-run",
                                null,
                                null,
                                null,
                                0m,
                                cap.Spent);
                            rows.Add(failedRow);
                            console.WriteLine(
                                $"{workload} {condition} #{bench.Index}: {served.Status}" +
                                (served.Error is null ? string.Empty : $" ({served.Error})"));
                            WriteOutputs(outputDirectory, rows, observations, spotCheckPath);
                            continue;
                        }

                        var promptTokens = served.UsagePromptTokens ?? promptEstimate;
                        var completionTokens = served.UsageCompletionTokens ?? options.MaxOutputTokens;
                        var servedCost = served.CostHeaderUsd ??
                                         (promptTokens / 1_000_000m * price.InPer1M) +
                                         (completionTokens / 1_000_000m * price.OutPer1M);
                        cap.Charge(servedCost);

                        var judgeStatus = "not-run";
                        int? correctness = null;
                        int? helpfulness = null;
                        int? groundedness = null;
                        var judgeCost = 0m;
                        var lastUser = LastUserText(request);
                        var hasContext = request.Messages.Any(message =>
                            string.Equals(message.Role, "system", StringComparison.OrdinalIgnoreCase) &&
                            message.GetText().Contains("context", StringComparison.OrdinalIgnoreCase));
                        var judgeRequest = JudgeRubric.BuildRequest(
                            options.JudgeModel,
                            lastUser,
                            served.Content,
                            hasContext);

                        var judgePromptEstimate = TokenEstimator.EstimatePrompt(judgeRequest);
                        var judgeWorstActual = (judgePromptEstimate / 1_000_000m * judgePrice.InPer1M) +
                                               (JudgeMaxOutputTokens / 1_000_000m * judgePrice.OutPer1M);
                        if (!cap.CanAfford(judgeWorstActual))
                        {
                            judgeStatus = "cap-reached";
                            stoppedAtCap = true;
                        }
                        else
                        {
                            var judged = await SendChatAsync(
                                client,
                                options.BaseUrl,
                                judgeRequest,
                                cacheDirective: "bypass",
                                cancellationToken).ConfigureAwait(false);
                            if (judged.Status != "ok")
                            {
                                judgeStatus = judged.Status;
                            }
                            else if (JudgeRubric.TryParse(judged.Content, out var score, out var error))
                            {
                                judgeStatus = "ok";
                                correctness = score.Correctness;
                                helpfulness = score.Helpfulness;
                                groundedness = score.Groundedness;
                            }
                            else
                            {
                                judgeStatus = "parse-error:" + (error ?? "invalid judge response");
                            }

                            if (judged.Status == "ok")
                            {
                                var judgePromptTokens = judged.UsagePromptTokens ?? judgePromptEstimate;
                                var judgeCompletionTokens = judged.UsageCompletionTokens ?? JudgeMaxOutputTokens;
                                judgeCost = judged.CostHeaderUsd ??
                                            (judgePromptTokens / 1_000_000m * judgePrice.InPer1M) +
                                            (judgeCompletionTokens / 1_000_000m * judgePrice.OutPer1M);
                                cap.Charge(judgeCost);
                            }
                        }

                        var row = new RealRunRow(
                            workload,
                            condition,
                            bench.Index,
                            model,
                            "ok",
                            promptTokens,
                            completionTokens,
                            servedCost,
                            options.JudgeModel,
                            judgeStatus,
                            correctness,
                            helpfulness,
                            groundedness,
                            judgeCost,
                            cap.Spent);
                        rows.Add(row);
                        if (judgeStatus == "ok")
                        {
                            observations.Add(new RealObservation(
                                workload,
                                condition,
                                bench.Index,
                                model,
                                lastUser,
                                served.Content,
                                options.JudgeModel,
                                judgeStatus,
                                correctness,
                                helpfulness,
                                groundedness));
                        }

                        WriteOutputs(outputDirectory, rows, observations, spotCheckPath);
                        console.WriteLine(
                            $"{workload} {condition} #{bench.Index}: ok " +
                            $"${servedCost:0.000000} + judge {judgeStatus} ${judgeCost:0.000000} " +
                            $"(spent ${cap.Spent:0.000000} of ${cap.Limit:0.00})");

                        if (stoppedAtCap)
                        {
                            break;
                        }
                    }

                    if (stoppedAtCap)
                    {
                        break;
                    }
                }

                if (stoppedAtCap)
                {
                    break;
                }
            }

            WriteCsv(runCsvPath, rows);
            WriteObservations(observationsPath, observations);
            WriteSpotCheck(spotCheckPath, observations);
            WriteSummary(outputDirectory, rows, observations, options, cap);
            console.WriteLine(
                $"Wrote {rows.Count} rows and {observations.Count} judged responses, " +
                $"spent {cap.Spent:0.0000} of {cap.Limit:0.00} USD.");
            return 0;
        }
        finally
        {
            client.DefaultRequestHeaders.Authorization = previousAuthorization;
        }
    }

    /// <summary>Reads a filled spot-check sheet and computes judge/human agreement.</summary>
    public static SpotCheckSummary AnalyzeSpotCheck(string sheetPath)
    {
        if (!File.Exists(sheetPath))
        {
            throw new FileNotFoundException("The spot-check sheet was not found.", sheetPath);
        }

        var table = ParseCsv(File.ReadAllLines(sheetPath));
        if (table.Count == 0)
        {
            throw new InvalidOperationException("The spot-check sheet is empty.");
        }

        var header = table[0];
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
        {
            index[header[i]] = i;
        }

        int total = 0;
        int evaluated = 0;
        int agreed = 0;
        var correctnessDiffs = new List<double>();
        var helpfulnessDiffs = new List<double>();
        var groundednessDiffs = new List<double>();

        foreach (var row in table.Skip(1))
        {
            if (row.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            total++;
            var humanCorrectness = ReadInt(row, index, "humanCorrectness");
            var humanHelpfulness = ReadInt(row, index, "humanHelpfulness");
            var humanGroundedness = ReadInt(row, index, "humanGroundedness");
            var humanAgrees = ReadBool(row, index, "humanAgrees");
            if (humanCorrectness is null &&
                humanHelpfulness is null &&
                humanGroundedness is null &&
                humanAgrees is null)
            {
                continue;
            }

            evaluated++;
            var judgeCorrectness = ReadInt(row, index, "judgeCorrectness");
            var judgeHelpfulness = ReadInt(row, index, "judgeHelpfulness");
            var judgeGroundedness = ReadInt(row, index, "judgeGroundedness");

            if (humanCorrectness is not null && judgeCorrectness is not null)
            {
                correctnessDiffs.Add(Math.Abs(humanCorrectness.Value - judgeCorrectness.Value));
            }

            if (humanHelpfulness is not null && judgeHelpfulness is not null)
            {
                helpfulnessDiffs.Add(Math.Abs(humanHelpfulness.Value - judgeHelpfulness.Value));
            }

            if (humanGroundedness is not null && judgeGroundedness is not null)
            {
                groundednessDiffs.Add(Math.Abs(humanGroundedness.Value - judgeGroundedness.Value));
            }

            bool rowAgreed;
            if (humanAgrees is not null)
            {
                rowAgreed = humanAgrees.Value;
            }
            else
            {
                rowAgreed = WithinOne(humanCorrectness, judgeCorrectness) &&
                            WithinOne(humanHelpfulness, judgeHelpfulness) &&
                            WithinOne(humanGroundedness, judgeGroundedness);
            }

            if (rowAgreed)
            {
                agreed++;
            }
        }

        return new SpotCheckSummary(
            sheetPath,
            total,
            evaluated,
            agreed,
            evaluated == 0 ? 0d : (double)agreed / evaluated,
            Mean(correctnessDiffs),
            Mean(helpfulnessDiffs),
            Mean(groundednessDiffs));
    }

    public static void WriteSpotCheckSummary(string sheetPath, string outputPath, SpotCheckSummary summary)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Real-model spot-check agreement");
        builder.AppendLine();
        builder.AppendLine($"Sheet: `{Path.GetFileName(sheetPath)}`");
        builder.AppendLine();
        builder.AppendLine("| Metric | Value |");
        builder.AppendLine("|---|---|");
        builder.AppendLine($"| Sheet rows | {summary.TotalRows} |");
        builder.AppendLine($"| Rows with human scores | {summary.EvaluatedRows} |");
        builder.AppendLine($"| Agreed rows | {summary.AgreedRows} |");
        builder.AppendLine($"| Agreement | {(summary.EvaluatedRows == 0 ? "n/a" : summary.AgreementRate.ToString("P2", CultureInfo.InvariantCulture))} |");
        builder.AppendLine($"| Mean abs correctness difference | {FormatDifference(summary.MeanAbsoluteCorrectnessDifference)} |");
        builder.AppendLine($"| Mean abs helpfulness difference | {FormatDifference(summary.MeanAbsoluteHelpfulnessDifference)} |");
        builder.AppendLine($"| Mean abs groundedness difference | {FormatDifference(summary.MeanAbsoluteGroundednessDifference)} |");
        builder.AppendLine();
        if (summary.EvaluatedRows == 0)
        {
            builder.AppendLine("No human scores have been filled in yet. Fill `humanCorrectness` and");
            builder.AppendLine("`humanHelpfulness` (and `humanGroundedness` when present) with 1-5 scores, or set");
            builder.AppendLine("`humanAgrees` to `true`/`false`, then run `./scripts/bench.ps1 -Mode spot-check` again.");
        }
        else
        {
            builder.AppendLine("Agreement means the human and judge scores are within one point on the 1-5 rubric");
            builder.AppendLine("for every scored dimension, unless the sheet provides `humanAgrees` directly.");
        }

        File.WriteAllText(outputPath, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void WriteOutputs(
        string outputDirectory,
        IReadOnlyList<RealRunRow> rows,
        IReadOnlyList<RealObservation> observations,
        string spotCheckPath)
    {
        WriteCsv(Path.Combine(outputDirectory, "real-run.csv"), rows);
        WriteObservations(Path.Combine(outputDirectory, "real-observations.jsonl"), observations);
        WriteSpotCheck(spotCheckPath, observations);
    }

    private static void WriteSummary(
        string outputDirectory,
        IReadOnlyList<RealRunRow> rows,
        IReadOnlyList<RealObservation> observations,
        Options options,
        SpendCap cap)
    {
        var successful = rows.Where(row => row.Status == "ok").ToList();
        var judged = rows.Count(row => row.JudgeStatus == "ok");
        var totalServed = rows.Sum(row => row.CostUsd);
        var totalJudge = rows.Sum(row => row.JudgeCostUsd);
        var builder = new StringBuilder();
        builder.AppendLine("# Real-model run summary");
        builder.AppendLine();
        builder.AppendLine("| Item | Value |");
        builder.AppendLine("|---|---|");
        builder.AppendLine($"| Gateway | `{options.BaseUrl}` |");
        builder.AppendLine($"| Premium model | `{options.PremiumModel}` |");
        builder.AppendLine($"| Auto model | `{options.AutoModel}` |");
        builder.AppendLine($"| Judge model | `{options.JudgeModel}` |");
        builder.AppendLine($"| Spend cap | ${options.MaxCost:0.00} |");
        builder.AppendLine($"| Spent (charged) | ${cap.Spent:0.0000} |");
        builder.AppendLine($"| Served cost rows | ${totalServed:0.000000} |");
        builder.AppendLine($"| Judge cost rows | ${totalJudge:0.000000} |");
        builder.AppendLine($"| Requests per workload/condition | {options.PerWorkload} |");
        builder.AppendLine($"| Successful served rows | {successful.Count} of {rows.Count} |");
        builder.AppendLine($"| Judged responses | {judged} |");
        builder.AppendLine($"| Spot-check items | {observations.Count} (max {SpotCheckLimit}) |");
        builder.AppendLine();
        builder.AppendLine("This is a capped real-model probe, not a full benchmark. It does not claim judged");
        builder.AppendLine("quality beyond the recorded rows; inspect `real-spot-check.csv` before quoting numbers.");
        File.WriteAllText(
            Path.Combine(outputDirectory, "real-run.md"),
            builder.ToString(),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static async Task<ChatCallResult> SendChatAsync(
        HttpClient client,
        string baseUrl,
        ChatRequest request,
        string? cacheDirective,
        CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(request, JsonDefaults.Api);
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var message = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = content
        };
        if (cacheDirective is not null)
        {
            message.Headers.TryAddWithoutValidation("x-tg-cache", cacheDirective);
        }

        try
        {
            using var response = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new ChatCallResult(
                    $"http-{(int)response.StatusCode}",
                    string.Empty,
                    null,
                    null,
                    null,
                    text[..Math.Min(200, text.Length)]);
            }

            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            var contentText = string.Empty;
            if (root.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("message", out var assistant) &&
                assistant.TryGetProperty("content", out var contentElement) &&
                contentElement.ValueKind == JsonValueKind.String)
            {
                contentText = contentElement.GetString() ?? string.Empty;
            }

            int? promptTokens = null;
            int? completionTokens = null;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("prompt_tokens", out var promptElement) &&
                    promptElement.TryGetInt32(out var promptValue))
                {
                    promptTokens = promptValue;
                }

                if (usage.TryGetProperty("completion_tokens", out var completionElement) &&
                    completionElement.TryGetInt32(out var completionValue))
                {
                    completionTokens = completionValue;
                }
            }

            decimal? costHeader = null;
            if (response.Headers.TryGetValues("x-tg-cost-usd", out var costValues))
            {
                var raw = costValues.FirstOrDefault();
                if (decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
                {
                    costHeader = parsed;
                }
            }

            return new ChatCallResult(
                "ok",
                contentText,
                promptTokens,
                completionTokens,
                costHeader,
                null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new ChatCallResult("transport-error", string.Empty, null, null, null, ex.Message);
        }
    }

    private static decimal WorstCaseChatCost(
        ChatRequest request,
        (decimal InPer1M, decimal OutPer1M) price,
        int maxOutputTokens)
    {
        var promptEstimate = TokenEstimator.EstimatePrompt(request);
        return (promptEstimate / 1_000_000m * price.InPer1M) +
               (maxOutputTokens / 1_000_000m * price.OutPer1M);
    }

    private static decimal WorstCaseJudgeCost(
        ChatRequest request,
        string judgeModel,
        (decimal InPer1M, decimal OutPer1M) price,
        int maxOutputTokens)
    {
        var lastUser = LastUserText(request);
        var history = request.Messages.Count > 1
            ? request.Messages[0].GetText()
            : string.Empty;
        var placeholderResponse = string.Join(' ', Enumerable.Repeat("token", Math.Max(1, maxOutputTokens)));
        var judgeRequest = JudgeRubric.BuildRequest(judgeModel, lastUser + " " + history, placeholderResponse, false);
        var promptEstimate = TokenEstimator.EstimatePrompt(judgeRequest);
        return (promptEstimate / 1_000_000m * price.InPer1M) +
               (JudgeMaxOutputTokens / 1_000_000m * price.OutPer1M);
    }

    private static string LastUserText(ChatRequest request)
    {
        for (var i = request.Messages.Count - 1; i >= 0; i--)
        {
            if (string.Equals(request.Messages[i].Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                return request.Messages[i].GetText();
            }
        }

        return string.Empty;
    }

    private static void WriteCsv(string path, IReadOnlyList<RealRunRow> rows)
    {
        var builder = new StringBuilder();
        builder.AppendLine(
            "workload,condition,index,model,status,promptTokens,completionTokens,costUsd," +
            "judgeModel,judgeStatus,judgeCorrectness,judgeHelpfulness,judgeGroundedness,judgeCostUsd,spentUsd");
        foreach (var row in rows)
        {
            builder.Append(Csv(row.Workload)).Append(',')
                .Append(Csv(row.Condition)).Append(',')
                .Append(row.Index).Append(',')
                .Append(Csv(row.Model)).Append(',')
                .Append(Csv(row.Status)).Append(',')
                .Append(row.PromptTokens).Append(',')
                .Append(row.CompletionTokens).Append(',')
                .Append(row.CostUsd.ToString("0.00000000", CultureInfo.InvariantCulture)).Append(',')
                .Append(Csv(row.JudgeModel)).Append(',')
                .Append(Csv(row.JudgeStatus)).Append(',')
                .Append(row.JudgeCorrectness?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                .Append(row.JudgeHelpfulness?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                .Append(row.JudgeGroundedness?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                .Append(row.JudgeCostUsd.ToString("0.00000000", CultureInfo.InvariantCulture)).Append(',')
                .Append(row.SpentUsd.ToString("0.00000000", CultureInfo.InvariantCulture))
                .AppendLine();
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static List<RealRunRow> ReadCsv(string path)
    {
        var rows = new List<RealRunRow>();
        if (!File.Exists(path))
        {
            return rows;
        }

        var table = ParseCsv(File.ReadAllLines(path));
        if (table.Count == 0)
        {
            return rows;
        }

        var header = table[0];
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
        {
            index[header[i]] = i;
        }

        foreach (var fields in table.Skip(1))
        {
            if (fields.Count == 0 || fields.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            if (!TryGet(fields, index, "workload", out var workload) ||
                !TryGet(fields, index, "condition", out var condition) ||
                !int.TryParse(Get(fields, index, "index"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var requestIndex) ||
                !TryGet(fields, index, "model", out var model) ||
                !TryGet(fields, index, "status", out var status))
            {
                continue;
            }

            rows.Add(new RealRunRow(
                workload,
                condition,
                requestIndex,
                model,
                status,
                ParseInt(Get(fields, index, "promptTokens")) ?? 0,
                ParseInt(Get(fields, index, "completionTokens")) ?? 0,
                ParseDecimal(Get(fields, index, "costUsd")) ?? 0m,
                Get(fields, index, "judgeModel"),
                Get(fields, index, "judgeStatus"),
                ParseInt(Get(fields, index, "judgeCorrectness")),
                ParseInt(Get(fields, index, "judgeHelpfulness")),
                ParseInt(Get(fields, index, "judgeGroundedness")),
                ParseDecimal(Get(fields, index, "judgeCostUsd")) ?? 0m,
                ParseDecimal(Get(fields, index, "spentUsd")) ?? 0m));
        }

        return rows;
    }

    private static void WriteObservations(string path, IReadOnlyList<RealObservation> observations)
    {
        var builder = new StringBuilder();
        foreach (var observation in observations)
        {
            builder.AppendLine(JsonSerializer.Serialize(observation, JsonDefaults.Api));
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static List<RealObservation> ReadObservations(string path)
    {
        var observations = new List<RealObservation>();
        if (!File.Exists(path))
        {
            return observations;
        }

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var observation = JsonSerializer.Deserialize<RealObservation>(line, JsonDefaults.Api);
                if (observation is not null)
                {
                    observations.Add(observation);
                }
            }
            catch (JsonException)
            {
                // Ignore a truncated trailing line from an interrupted run.
            }
        }

        return observations;
    }

    private static void WriteSpotCheck(string path, IReadOnlyList<RealObservation> observations)
    {
        var ordered = observations
            .OrderBy(observation => WorkloadOrder(observation.Workload))
            .ThenBy(observation => observation.Condition, StringComparer.Ordinal)
            .ThenBy(observation => observation.Index)
            .ToList();
        var selected = new List<RealObservation>();
        if (ordered.Count <= SpotCheckLimit)
        {
            selected.AddRange(ordered);
        }
        else
        {
            var used = new HashSet<int>();
            for (var i = 0; i < SpotCheckLimit; i++)
            {
                var position = (int)Math.Round(i * (ordered.Count - 1d) / (SpotCheckLimit - 1d));
                while (!used.Add(position) && position < ordered.Count - 1)
                {
                    position++;
                }

                selected.Add(ordered[position]);
            }
        }

        var builder = new StringBuilder();
        builder.AppendLine(
            "workload,condition,index,model,prompt,response,judgeModel,judgeStatus," +
            "judgeCorrectness,judgeHelpfulness,judgeGroundedness," +
            "humanCorrectness,humanHelpfulness,humanGroundedness,humanAgrees,notes");
        foreach (var observation in selected)
        {
            var fields = new[]
            {
                observation.Workload,
                observation.Condition,
                observation.Index.ToString(CultureInfo.InvariantCulture),
                observation.Model,
                observation.Prompt,
                observation.Response,
                observation.JudgeModel,
                observation.JudgeStatus,
                observation.JudgeCorrectness?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                observation.JudgeHelpfulness?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                observation.JudgeGroundedness?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty
            };
            builder.AppendLine(string.Join(',', fields.Select(Csv)));
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static List<List<string>> ParseCsv(IEnumerable<string> lines)
    {
        var text = string.Join("\n", lines);
        var table = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var character = text[i];
            if (inQuotes)
            {
                if (character == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(character);
                }

                continue;
            }

            switch (character)
            {
                case '"':
                    inQuotes = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    row.Add(field.ToString());
                    field.Clear();
                    if (row.Count > 1 || !string.IsNullOrEmpty(row[0]))
                    {
                        table.Add(row);
                    }

                    row = [];
                    break;
                default:
                    field.Append(character);
                    break;
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            if (row.Count > 1 || !string.IsNullOrEmpty(row[0]))
            {
                table.Add(row);
            }
        }

        return table;
    }

    private static string Csv(string? value)
    {
        value ??= string.Empty;
        return value.Contains(',', StringComparison.Ordinal) ||
               value.Contains('"', StringComparison.Ordinal) ||
               value.Contains('\n', StringComparison.Ordinal) ||
               value.Contains('\r', StringComparison.Ordinal)
            ? '"' + value.Replace("\"", "\"\"", StringComparison.Ordinal) + '"'
            : value;
    }

    private static bool TryGet(IReadOnlyList<string> fields, IReadOnlyDictionary<string, int> index, string name, out string value)
    {
        value = Get(fields, index, name);
        return !string.IsNullOrEmpty(value);
    }

    private static string Get(IReadOnlyList<string> fields, IReadOnlyDictionary<string, int> index, string name) =>
        index.TryGetValue(name, out var position) && position < fields.Count ? fields[position] : string.Empty;

    private static int? ParseInt(string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    private static decimal? ParseDecimal(string value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    private static int? ReadInt(IReadOnlyList<string> row, IReadOnlyDictionary<string, int> index, string name) =>
        ParseInt(Get(row, index, name));

    private static bool? ReadBool(IReadOnlyList<string> row, IReadOnlyDictionary<string, int> index, string name)
    {
        var value = Get(row, index, name);
        return bool.TryParse(value, out var parsed) ? parsed : null;
    }

    private static bool WithinOne(int? human, int? judge) =>
        human is null || judge is null || Math.Abs(human.Value - judge.Value) <= 1;

    private static double? Mean(IReadOnlyList<double> values) =>
        values.Count == 0 ? null : values.Average();

    private static string FormatDifference(double? value) =>
        value is null ? "n/a" : value.Value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Key(string workload, string condition, int index) =>
        $"{workload}|{condition}|{index}";

    private static int WorkloadOrder(string workload)
    {
        var index = WorkloadGenerator.AllWorkloads.ToList().IndexOf(workload);
        return index < 0 ? int.MaxValue : index;
    }

    private sealed record PricingTable(
        Dictionary<string, (decimal InPer1M, decimal OutPer1M)> Prices,
        JsonElement Routing);

    private static PricingTable LoadPricing(string appSettingsPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(appSettingsPath));
        var root = document.RootElement;
        var routing = GetProperty(root, "Routing") ??
                      throw new InvalidOperationException("appsettings.json has no Routing section.");
        var deployments = GetProperty(routing, "deployments") ??
                          throw new InvalidOperationException("Routing has no deployments section.");
        var prices = new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
        foreach (var deployment in deployments.EnumerateObject())
        {
            var price = GetProperty(deployment.Value, "price");
            if (price is null)
            {
                continue;
            }

            prices[deployment.Name] = (
                ReadDecimal(price.Value, "inPer1M"),
                ReadDecimal(price.Value, "outPer1M"));
        }

        if (prices.Count == 0)
        {
            throw new InvalidOperationException("Routing:deployments has no priced deployments.");
        }

        var clonedRouting = GetProperty(root, "Routing");
        return new PricingTable(prices, clonedRouting is null ? default : clonedRouting.Value.Clone());
    }

    private static JsonElement? GetProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static decimal ReadDecimal(JsonElement element, string name)
    {
        var value = GetProperty(element, name);
        return value is not null && value.Value.ValueKind == JsonValueKind.Number
            ? value.Value.GetDecimal()
            : 0m;
    }

    private static string? ReadString(JsonElement element, string name)
    {
        var value = GetProperty(element, name);
        return value is not null && value.Value.ValueKind == JsonValueKind.String
            ? value.Value.GetString()
            : null;
    }

    private sealed record ChatCallResult(
        string Status,
        string Content,
        int? UsagePromptTokens,
        int? UsageCompletionTokens,
        decimal? CostHeaderUsd,
        string? Error);

    /// <summary>Resolves aliases, policies and deployments to their most expensive price.</summary>
    private sealed class PriceResolver
    {
        private readonly Dictionary<string, (decimal InPer1M, decimal OutPer1M)> _prices;
        private readonly JsonElement _routing;

        public PriceResolver(
            Dictionary<string, (decimal InPer1M, decimal OutPer1M)> prices,
            JsonElement routing)
        {
            _prices = prices;
            _routing = routing;
        }

        public (decimal InPer1M, decimal OutPer1M) ResolveWorstCase(string model)
        {
            var result = Resolve(model, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            return result ?? throw new InvalidOperationException(
                $"No price for model or alias '{model}'. Configure it under Routing:deployments in appsettings.json.");
        }

        private (decimal InPer1M, decimal OutPer1M)? Resolve(string model, HashSet<string> visiting)
        {
            if (!visiting.Add(model))
            {
                return null;
            }

            try
            {
                if (_prices.TryGetValue(model, out var price))
                {
                    return price;
                }

                var routing = _routing;
                if (routing.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                var aliases = GetProperty(routing, "aliases");
                var alias = aliases is not null ? GetProperty(aliases.Value, model) : null;
                if (alias is not null)
                {
                    return ResolveTargets(GetTargets(alias.Value), visiting);
                }

                var policies = GetProperty(routing, "policies");
                var policy = policies is not null ? GetProperty(policies.Value, model) : null;
                if (policy is not null)
                {
                    return ResolveTargets(GetTargets(policy.Value), visiting);
                }

                return null;
            }
            finally
            {
                visiting.Remove(model);
            }
        }

        private (decimal InPer1M, decimal OutPer1M)? ResolveTargets(
            IEnumerable<string> targets,
            HashSet<string> visiting)
        {
            decimal maxIn = 0m;
            decimal maxOut = 0m;
            var found = false;
            foreach (var target in targets)
            {
                var resolved = Resolve(target, visiting);
                if (resolved is null)
                {
                    continue;
                }

                found = true;
                maxIn = Math.Max(maxIn, resolved.Value.InPer1M);
                maxOut = Math.Max(maxOut, resolved.Value.OutPer1M);
            }

            return found ? (maxIn, maxOut) : null;
        }

        private static IEnumerable<string> GetTargets(JsonElement config)
        {
            var targets = new List<string>();
            var chain = GetProperty(config, "chain");
            if (chain is not null && chain.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in chain.Value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        targets.Add(item.GetString()!);
                    }
                }
            }

            var policy = ReadString(config, "policy");
            if (!string.IsNullOrWhiteSpace(policy))
            {
                targets.Add(policy);
            }

            var use = ReadString(config, "use");
            if (!string.IsNullOrWhiteSpace(use))
            {
                targets.Add(use);
            }

            var rules = GetProperty(config, "rules");
            if (rules is not null && rules.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var rule in rules.Value.EnumerateArray())
                {
                    var ruleUse = ReadString(rule, "use");
                    if (!string.IsNullOrWhiteSpace(ruleUse))
                    {
                        targets.Add(ruleUse);
                    }
                }
            }

            var defaultTarget = ReadString(config, "default");
            if (!string.IsNullOrWhiteSpace(defaultTarget))
            {
                targets.Add(defaultTarget);
            }

            return targets;
        }
    }
}
