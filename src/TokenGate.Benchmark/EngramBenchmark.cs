using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TokenGate.Benchmark;

/// <summary>One coding task in an Engram joint-benchmark task set.</summary>
public sealed record EngramTask(
    string Id,
    string Title,
    string Category,
    string Prompt,
    string SuccessCriteria);

/// <summary>The frozen task set shared by the E0 and E1 conditions.</summary>
public sealed record EngramTaskSet(
    int Version,
    string Repo,
    string Commit,
    IReadOnlyList<EngramTask> Tasks);

/// <summary>One TokenGate request export row projected to the fields the report needs.</summary>
public sealed record EngramRequestRow(
    string Id,
    string KeyId,
    string? App,
    string? Feature,
    string? Tags,
    long PromptTokens,
    long CompletionTokens,
    long CachedPromptTokens,
    decimal CostUsd,
    string? ServedDeployment,
    string? CacheStatus,
    DateTimeOffset? CreatedAt);

/// <summary>A request attributed to one condition, task and attempt.</summary>
public sealed record EngramAttributedRequest(
    string Id,
    string Condition,
    string TaskId,
    int Attempt,
    long PromptTokens,
    long CompletionTokens,
    long CachedPromptTokens,
    decimal CostUsd,
    string? ServedDeployment,
    string? CacheStatus,
    DateTimeOffset? CreatedAt);

/// <summary>One agent run outcome recorded by the protocol runner.</summary>
public sealed record EngramOutcome(
    string TaskId,
    string Condition,
    int Attempt,
    bool Success,
    double WallTimeSeconds,
    string? Notes);

/// <summary>Per task and condition aggregate used by the markdown table.</summary>
public sealed record EngramTaskConditionSummary(
    string TaskId,
    string Condition,
    int Runs,
    int Successes,
    double SuccessRate,
    long PromptTokens,
    long CachedPromptTokens,
    long CompletionTokens,
    decimal CostUsd,
    int Calls,
    double MeanWallTimeSeconds);

/// <summary>One matched E0/E1 pair (task and attempt) with measured reductions.</summary>
public sealed record EngramPairSummary(
    string TaskId,
    int Attempt,
    bool SuccessE0,
    bool SuccessE1,
    long PromptTokensE0,
    long PromptTokensE1,
    long CachedPromptTokensE0,
    long CachedPromptTokensE1,
    long CompletionTokensE0,
    long CompletionTokensE1,
    decimal CostUsdE0,
    decimal CostUsdE1,
    int CallsE0,
    int CallsE1,
    double WallTimeSecondsE0,
    double WallTimeSecondsE1,
    double InputTokenReduction,
    double CostReduction);

/// <summary>Aggregate distribution for one measure (mean, median and bootstrap 95% CI).</summary>
public sealed record EngramDistribution(
    int Samples,
    double Mean,
    double Median,
    double CiLow,
    double CiHigh);

/// <summary>Whole-run aggregate results written to JSON and markdown.</summary>
public sealed record EngramReportSummary(
    int Tasks,
    int Pairs,
    int UnattributedRequests,
    int MissingCounterpartPairs,
    EngramDistribution InputTokenReduction,
    EngramDistribution CostReduction,
    double SuccessRateE0,
    double SuccessRateE1,
    long TotalPromptTokensE0,
    long TotalPromptTokensE1,
    long TotalCachedPromptTokensE0,
    long TotalCachedPromptTokensE1,
    long TotalCompletionTokensE0,
    long TotalCompletionTokensE1,
    decimal TotalCostUsdE0,
    decimal TotalCostUsdE1,
    int TotalCallsE0,
    int TotalCallsE1,
    IReadOnlyList<EngramTaskConditionSummary> PerTask,
    IReadOnlyList<EngramPairSummary> PairRows);

/// <summary>
/// P11 Engram joint-benchmark scaffolding: task-set validation, TokenGate request attribution,
/// outcome matching and report generation. Engram itself is never modified or called; TokenGate
/// only observes the requests each condition sends.
/// </summary>
public static class EngramBenchmark
{
    public const int MinimumTasks = 10;
    public const int MaximumTasks = 20;
    public const int DefaultBootstrapIterations = 5000;
    public const int DefaultBootstrapSeed = 20261217;

    private static readonly string[] AllowedCategories =
    [
        "bug-fix",
        "feature",
        "refactor",
        "explain-code"
    ];

    private static readonly Regex TaskTagPattern = new(
        "(?:^|[,;\\s])task[=:-]([A-Za-z0-9_.-]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex AttemptTagPattern = new(
        "(?:^|[,;\\s])attempt[=:-]([0-9]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static EngramTaskSet LoadTaskSet(string path)
    {
        var json = File.ReadAllText(path);
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        var document = JsonSerializer.Deserialize<EngramTaskSetDocument>(json, options)
            ?? throw new InvalidOperationException($"Task set '{path}' is empty.");
        var tasks = (document.Tasks ?? [])
            .Select(task => new EngramTask(
                (task.Id ?? string.Empty).Trim(),
                (task.Title ?? string.Empty).Trim(),
                (task.Category ?? string.Empty).Trim(),
                (task.Prompt ?? string.Empty).Trim(),
                (task.SuccessCriteria ?? string.Empty).Trim()))
            .ToList();
        var taskSet = new EngramTaskSet(
            document.Version,
            (document.Repo ?? string.Empty).Trim(),
            (document.Commit ?? string.Empty).Trim(),
            tasks);
        var errors = ValidateTaskSet(taskSet);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                "Invalid Engram task set:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(error => "  - " + error)));
        }

        return taskSet;
    }

    public static IReadOnlyList<string> ValidateTaskSet(EngramTaskSet taskSet)
    {
        var errors = new List<string>();
        if (taskSet.Version != 1)
        {
            errors.Add("version must be 1.");
        }

        if (string.IsNullOrWhiteSpace(taskSet.Repo))
        {
            errors.Add("repo is required.");
        }

        if (string.IsNullOrWhiteSpace(taskSet.Commit))
        {
            errors.Add("commit is required.");
        }

        if (taskSet.Tasks.Count < MinimumTasks || taskSet.Tasks.Count > MaximumTasks)
        {
            errors.Add($"tasks must contain between {MinimumTasks} and {MaximumTasks} entries (found {taskSet.Tasks.Count}).");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in taskSet.Tasks)
        {
            if (string.IsNullOrWhiteSpace(task.Id))
            {
                errors.Add("every task needs an id.");
            }
            else if (!ids.Add(task.Id))
            {
                errors.Add($"duplicate task id '{task.Id}'.");
            }

            if (string.IsNullOrWhiteSpace(task.Title))
            {
                errors.Add($"task '{task.Id}' needs a title.");
            }

            if (!AllowedCategories.Contains(task.Category, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add(
                    $"task '{task.Id}' has invalid category '{task.Category}'; " +
                    $"allowed values are {string.Join(", ", AllowedCategories)}.");
            }

            if (string.IsNullOrWhiteSpace(task.Prompt))
            {
                errors.Add($"task '{task.Id}' needs a verbatim prompt.");
            }

            if (string.IsNullOrWhiteSpace(task.SuccessCriteria))
            {
                errors.Add($"task '{task.Id}' needs successCriteria decided before running.");
            }
        }

        return errors;
    }

    public static EngramRequestRow ParseRequestCsvRow(
        IReadOnlyDictionary<string, string> row,
        int rowNumber)
    {
        string Value(string name) => row.TryGetValue(name, out var value) ? value : string.Empty;

        static long ParseLong(string value, string column, int line)
        {
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                throw new InvalidOperationException($"Request row {line}: '{column}' is not an integer ('{value}').");
            }

            return parsed;
        }

        if (!decimal.TryParse(
                Value("costUsd"),
                NumberStyles.Number,
                CultureInfo.InvariantCulture,
                out var cost))
        {
            throw new InvalidOperationException($"Request row {rowNumber}: 'costUsd' is not a number ('{Value("costUsd")}').");
        }

        DateTimeOffset? createdAt = null;
        if (!string.IsNullOrWhiteSpace(Value("createdAt")))
        {
            if (DateTimeOffset.TryParse(
                    Value("createdAt"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsedAt))
            {
                createdAt = parsedAt;
            }
        }

        var id = Value("id");
        if (string.IsNullOrWhiteSpace(id))
        {
            id = "row-" + rowNumber.ToString(CultureInfo.InvariantCulture);
        }

        return new EngramRequestRow(
            id,
            Value("keyId"),
            NullIfEmpty(Value("app")),
            NullIfEmpty(Value("feature")),
            NullIfEmpty(Value("tags")),
            ParseLong(Value("promptTokens"), "promptTokens", rowNumber),
            ParseLong(Value("completionTokens"), "completionTokens", rowNumber),
            ParseLong(Value("cachedPromptTokens"), "cachedPromptTokens", rowNumber),
            cost,
            NullIfEmpty(Value("servedDeployment")),
            NullIfEmpty(Value("cacheStatus")),
            createdAt);
    }

    public static IReadOnlyList<EngramRequestRow> ReadRequestCsv(string path)
    {
        var records = ReadCsv(path);
        if (records.Count == 0)
        {
            throw new InvalidOperationException($"Request CSV '{path}' is empty.");
        }

        var headers = records[0];
        var rows = new List<EngramRequestRow>();
        for (var index = 1; index < records.Count; index++)
        {
            var record = records[index];
            if (record.Count == 1 && string.IsNullOrWhiteSpace(record[0]))
            {
                continue;
            }

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var column = 0; column < headers.Count && column < record.Count; column++)
            {
                map[headers[column]] = record[column];
            }

            rows.Add(ParseRequestCsvRow(map, index + 1));
        }

        return rows;
    }

    public static IReadOnlyList<EngramOutcome> ReadOutcomeCsv(string path)
    {
        var records = ReadCsv(path);
        if (records.Count == 0)
        {
            throw new InvalidOperationException($"Outcome CSV '{path}' is empty.");
        }

        var headers = records[0];
        var headerMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < headers.Count; index++)
        {
            headerMap[headers[index]] = index;
        }

        foreach (var required in new[] { "taskId", "condition", "attempt", "success", "wallTimeSeconds" })
        {
            if (!headerMap.ContainsKey(required))
            {
                throw new InvalidOperationException($"Outcome CSV is missing required column '{required}'.");
            }
        }

        var rows = new List<EngramOutcome>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 1; index < records.Count; index++)
        {
            var record = records[index];
            if (record.Count == 1 && string.IsNullOrWhiteSpace(record[0]))
            {
                continue;
            }

            string Value(string column) =>
                headerMap.TryGetValue(column, out var position) && position < record.Count
                    ? record[position].Trim()
                    : string.Empty;

            var taskId = Value("taskId");
            var condition = NormalizeCondition(Value("condition"))
                ?? throw new InvalidOperationException($"Outcome row {index + 1}: condition must be E0 or E1.");
            if (string.IsNullOrWhiteSpace(taskId))
            {
                throw new InvalidOperationException($"Outcome row {index + 1}: taskId is required.");
            }

            if (!int.TryParse(Value("attempt"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var attempt) ||
                attempt < 1)
            {
                throw new InvalidOperationException($"Outcome row {index + 1}: attempt must be a positive integer.");
            }

            bool success;
            var successText = Value("success").Trim();
            if (successText.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                successText.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                successText == "1")
            {
                success = true;
            }
            else if (successText.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                     successText.Equals("no", StringComparison.OrdinalIgnoreCase) ||
                     successText == "0")
            {
                success = false;
            }
            else
            {
                throw new InvalidOperationException($"Outcome row {index + 1}: success must be true or false.");
            }

            if (!double.TryParse(
                    Value("wallTimeSeconds"),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var wallTime) ||
                wallTime < 0)
            {
                throw new InvalidOperationException($"Outcome row {index + 1}: wallTimeSeconds must be a non-negative number.");
            }

            if (!seen.Add($"{taskId}|{condition}|{attempt}"))
            {
                throw new InvalidOperationException(
                    $"Outcome CSV has a duplicate row for task '{taskId}', condition '{condition}', attempt {attempt}.");
            }

            rows.Add(new EngramOutcome(
                taskId,
                condition,
                attempt,
                success,
                wallTime,
                NullIfEmpty(Value("notes"))));
        }

        return rows;
    }

    public static EngramAttributedRequest? AttributeRequest(EngramRequestRow row)
    {
        var condition = ConditionFromApp(row.App) ?? ConditionFromTags(row.Tags);
        if (condition is null)
        {
            return null;
        }

        var taskId = "unattributed";
        if (!string.IsNullOrWhiteSpace(row.Tags))
        {
            var match = TaskTagPattern.Match(row.Tags);
            if (match.Success)
            {
                taskId = match.Groups[1].Value;
            }
        }

        var attempt = 1;
        if (!string.IsNullOrWhiteSpace(row.Tags))
        {
            var match = AttemptTagPattern.Match(row.Tags);
            if (match.Success &&
                int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                parsed >= 1)
            {
                attempt = parsed;
            }
        }

        return new EngramAttributedRequest(
            row.Id,
            condition,
            taskId,
            attempt,
            row.PromptTokens,
            row.CompletionTokens,
            row.CachedPromptTokens,
            row.CostUsd,
            row.ServedDeployment,
            row.CacheStatus,
            row.CreatedAt);
    }

    public static IReadOnlyList<EngramAttributedRequest> AttributeRequests(
        IEnumerable<EngramRequestRow> rows)
    {
        var attributed = new List<EngramAttributedRequest>();
        foreach (var row in rows)
        {
            var result = AttributeRequest(row);
            if (result is not null)
            {
                attributed.Add(result);
            }
        }

        return attributed;
    }

    public static EngramReportSummary BuildReport(
        EngramTaskSet taskSet,
        IReadOnlyList<EngramAttributedRequest> requests,
        IReadOnlyList<EngramOutcome> outcomes,
        int bootstrapIterations = DefaultBootstrapIterations,
        int bootstrapSeed = DefaultBootstrapSeed)
    {
        var taskIds = taskSet.Tasks.Select(task => task.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var knownOutcomes = new Dictionary<string, EngramOutcome>(StringComparer.OrdinalIgnoreCase);
        foreach (var outcome in outcomes)
        {
            if (!taskIds.Contains(outcome.TaskId))
            {
                throw new InvalidOperationException(
                    $"Outcome references task '{outcome.TaskId}', which is not in the task set.");
            }

            knownOutcomes[$"{outcome.TaskId}|{outcome.Condition}|{outcome.Attempt}"] = outcome;
        }

        var knownRequests = new Dictionary<string, List<EngramAttributedRequest>>(StringComparer.OrdinalIgnoreCase);
        var unattributed = 0;
        foreach (var request in requests)
        {
            var key = $"{request.TaskId}|{request.Condition}|{request.Attempt}";
            if (!knownOutcomes.ContainsKey(key))
            {
                // Requests without a matching outcome cannot be pinned to a counted run. They are
                // reported so a misconfigured tag/attempt is visible instead of silently dropped.
                unattributed++;
                continue;
            }

            if (!knownRequests.TryGetValue(key, out var list))
            {
                list = [];
                knownRequests[key] = list;
            }

            list.Add(request);
        }

        var perTask = new List<EngramTaskConditionSummary>();
        foreach (var task in taskSet.Tasks)
        {
            foreach (var condition in new[] { "E0", "E1" })
            {
                var runs = outcomes
                    .Where(outcome =>
                        outcome.TaskId.Equals(task.Id, StringComparison.OrdinalIgnoreCase) &&
                        outcome.Condition == condition)
                    .OrderBy(outcome => outcome.Attempt)
                    .ToList();
                if (runs.Count == 0)
                {
                    continue;
                }

                var requestsForCondition = runs
                    .SelectMany(run => knownRequests.TryGetValue(
                        $"{task.Id}|{condition}|{run.Attempt}",
                        out var list)
                        ? list
                        : Enumerable.Empty<EngramAttributedRequest>())
                    .ToList();
                var successes = runs.Count(run => run.Success);
                perTask.Add(new EngramTaskConditionSummary(
                    task.Id,
                    condition,
                    runs.Count,
                    successes,
                    (double)successes / runs.Count,
                    requestsForCondition.Sum(request => request.PromptTokens),
                    requestsForCondition.Sum(request => request.CachedPromptTokens),
                    requestsForCondition.Sum(request => request.CompletionTokens),
                    requestsForCondition.Sum(request => request.CostUsd),
                    requestsForCondition.Count,
                    runs.Average(run => run.WallTimeSeconds)));
            }
        }

        var pairs = new List<EngramPairSummary>();
        var missingCounterpart = 0;
        var matchedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in taskSet.Tasks)
        {
            var attempts = outcomes
                .Where(outcome => outcome.TaskId.Equals(task.Id, StringComparison.OrdinalIgnoreCase))
                .Select(outcome => outcome.Attempt)
                .Distinct()
                .OrderBy(attempt => attempt);
            foreach (var attempt in attempts)
            {
                var e0 = outcomes.FirstOrDefault(outcome =>
                    outcome.TaskId.Equals(task.Id, StringComparison.OrdinalIgnoreCase) &&
                    outcome.Condition == "E0" &&
                    outcome.Attempt == attempt);
                var e1 = outcomes.FirstOrDefault(outcome =>
                    outcome.TaskId.Equals(task.Id, StringComparison.OrdinalIgnoreCase) &&
                    outcome.Condition == "E1" &&
                    outcome.Attempt == attempt);
                if (e0 is null || e1 is null)
                {
                    missingCounterpart++;
                    continue;
                }

                var e0Requests = knownRequests.TryGetValue($"{task.Id}|E0|{attempt}", out var list0)
                    ? list0
                    : [];
                var e1Requests = knownRequests.TryGetValue($"{task.Id}|E1|{attempt}", out var list1)
                    ? list1
                    : [];
                matchedKeys.Add($"{task.Id}|E0|{attempt}");
                matchedKeys.Add($"{task.Id}|E1|{attempt}");

                var promptE0 = e0Requests.Sum(request => request.PromptTokens);
                var promptE1 = e1Requests.Sum(request => request.PromptTokens);
                var costE0 = e0Requests.Sum(request => request.CostUsd);
                var costE1 = e1Requests.Sum(request => request.CostUsd);
                pairs.Add(new EngramPairSummary(
                    task.Id,
                    attempt,
                    e0.Success,
                    e1.Success,
                    promptE0,
                    promptE1,
                    e0Requests.Sum(request => request.CachedPromptTokens),
                    e1Requests.Sum(request => request.CachedPromptTokens),
                    e0Requests.Sum(request => request.CompletionTokens),
                    e1Requests.Sum(request => request.CompletionTokens),
                    costE0,
                    costE1,
                    e0Requests.Count,
                    e1Requests.Count,
                    e0.WallTimeSeconds,
                    e1.WallTimeSeconds,
                    Reduction(promptE0, promptE1),
                    Reduction((double)costE0, (double)costE1)));
            }
        }

        var inputDistribution = Distribution(
            pairs.Select(pair => pair.InputTokenReduction).ToList(),
            bootstrapIterations,
            bootstrapSeed);
        var costDistribution = Distribution(
            pairs.Select(pair => pair.CostReduction).ToList(),
            bootstrapIterations,
            bootstrapSeed);
        var e0Outcomes = outcomes.Where(outcome => outcome.Condition == "E0").ToList();
        var e1Outcomes = outcomes.Where(outcome => outcome.Condition == "E1").ToList();

        return new EngramReportSummary(
            taskSet.Tasks.Count,
            pairs.Count,
            unattributed,
            missingCounterpart,
            inputDistribution,
            costDistribution,
            Rate(e0Outcomes),
            Rate(e1Outcomes),
            pairs.Sum(pair => pair.PromptTokensE0),
            pairs.Sum(pair => pair.PromptTokensE1),
            pairs.Sum(pair => pair.CachedPromptTokensE0),
            pairs.Sum(pair => pair.CachedPromptTokensE1),
            pairs.Sum(pair => pair.CompletionTokensE0),
            pairs.Sum(pair => pair.CompletionTokensE1),
            pairs.Sum(pair => pair.CostUsdE0),
            pairs.Sum(pair => pair.CostUsdE1),
            pairs.Sum(pair => pair.CallsE0),
            pairs.Sum(pair => pair.CallsE1),
            perTask,
            pairs);
    }

    public static void WriteReport(
        string outputDirectory,
        EngramTaskSet taskSet,
        IReadOnlyList<EngramRequestRow> requestRows,
        IReadOnlyList<EngramAttributedRequest> attributedRequests,
        IReadOnlyList<EngramOutcome> outcomes,
        EngramReportSummary summary,
        string label,
        bool mock)
    {
        Directory.CreateDirectory(outputDirectory);

        WriteAttributedRequestsCsv(Path.Combine(outputDirectory, "requests-by-condition.csv"), attributedRequests);
        WritePerTaskCsv(Path.Combine(outputDirectory, "per-task.csv"), summary.PerTask);
        WritePairsCsv(Path.Combine(outputDirectory, "pairs.csv"), summary.PairRows);
        WriteSummaryJson(Path.Combine(outputDirectory, "summary.json"), summary, label, mock, outcomes.Count);
        WriteMarkdown(
            Path.Combine(outputDirectory, "report.md"),
            taskSet,
            requestRows.Count,
            outcomes,
            summary,
            label,
            mock);
    }

    public static void WriteAttributedRequestsCsv(
        string path,
        IReadOnlyList<EngramAttributedRequest> requests)
    {
        var builder = new StringBuilder();
        builder.AppendLine(
            "id,condition,taskId,attempt,promptTokens,completionTokens,cachedPromptTokens,costUsd," +
            "servedDeployment,cacheStatus,createdAt");
        foreach (var request in requests)
        {
            builder.Append(Csv(request.Id)).Append(',')
                .Append(Csv(request.Condition)).Append(',')
                .Append(Csv(request.TaskId)).Append(',')
                .Append(request.Attempt.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(request.PromptTokens.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(request.CompletionTokens.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(request.CachedPromptTokens.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(request.CostUsd.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(Csv(request.ServedDeployment)).Append(',')
                .Append(Csv(request.CacheStatus)).Append(',')
                .Append(Csv(request.CreatedAt?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty))
                .AppendLine();
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    public static void WritePerTaskCsv(string path, IReadOnlyList<EngramTaskConditionSummary> rows)
    {
        var builder = new StringBuilder();
        builder.AppendLine(
            "taskId,condition,runs,successes,successRate,promptTokens,cachedPromptTokens," +
            "completionTokens,costUsd,calls,meanWallTimeSeconds");
        foreach (var row in rows)
        {
            builder.Append(Csv(row.TaskId)).Append(',')
                .Append(Csv(row.Condition)).Append(',')
                .Append(row.Runs.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.Successes.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.SuccessRate.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(row.PromptTokens.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CachedPromptTokens.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CompletionTokens.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CostUsd.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.Calls.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.MeanWallTimeSeconds.ToString("0.0000", CultureInfo.InvariantCulture))
                .AppendLine();
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    public static void WritePairsCsv(string path, IReadOnlyList<EngramPairSummary> rows)
    {
        var builder = new StringBuilder();
        builder.AppendLine(
            "taskId,attempt,successE0,successE1,promptTokensE0,promptTokensE1," +
            "cachedPromptTokensE0,cachedPromptTokensE1,completionTokensE0,completionTokensE1," +
            "costUsdE0,costUsdE1,callsE0,callsE1,wallTimeSecondsE0,wallTimeSecondsE1," +
            "inputTokenReduction,costReduction");
        foreach (var row in rows)
        {
            builder.Append(Csv(row.TaskId)).Append(',')
                .Append(row.Attempt.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.SuccessE0 ? "true" : "false").Append(',')
                .Append(row.SuccessE1 ? "true" : "false").Append(',')
                .Append(row.PromptTokensE0.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.PromptTokensE1.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CachedPromptTokensE0.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CachedPromptTokensE1.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CompletionTokensE0.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CompletionTokensE1.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CostUsdE0.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CostUsdE1.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CallsE0.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CallsE1.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.WallTimeSecondsE0.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(row.WallTimeSecondsE1.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                .Append(row.InputTokenReduction.ToString("0.000000", CultureInfo.InvariantCulture)).Append(',')
                .Append(row.CostReduction.ToString("0.000000", CultureInfo.InvariantCulture))
                .AppendLine();
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    public static void WriteSummaryJson(
        string path,
        EngramReportSummary summary,
        string label,
        bool mock,
        int outcomeRows)
    {
        var payload = new
        {
            label,
            mock,
            outcomeRows,
            tasks = summary.Tasks,
            pairs = summary.Pairs,
            unattributedRequests = summary.UnattributedRequests,
            missingCounterpartPairs = summary.MissingCounterpartPairs,
            inputTokenReduction = summary.InputTokenReduction,
            costReduction = summary.CostReduction,
            successRateE0 = summary.SuccessRateE0,
            successRateE1 = summary.SuccessRateE1,
            totals = new
            {
                promptTokensE0 = summary.TotalPromptTokensE0,
                promptTokensE1 = summary.TotalPromptTokensE1,
                cachedPromptTokensE0 = summary.TotalCachedPromptTokensE0,
                cachedPromptTokensE1 = summary.TotalCachedPromptTokensE1,
                completionTokensE0 = summary.TotalCompletionTokensE0,
                completionTokensE1 = summary.TotalCompletionTokensE1,
                costUsdE0 = summary.TotalCostUsdE0,
                costUsdE1 = summary.TotalCostUsdE1,
                callsE0 = summary.TotalCallsE0,
                callsE1 = summary.TotalCallsE1
            }
        };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        File.WriteAllText(path, json + Environment.NewLine, new UTF8Encoding(false));
    }

    private static void WriteMarkdown(
        string path,
        EngramTaskSet taskSet,
        int requestRows,
        IReadOnlyList<EngramOutcome> outcomes,
        EngramReportSummary summary,
        string label,
        bool mock)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Engram joint benchmark report");
        builder.AppendLine();
        if (mock)
        {
            builder.AppendLine("> **Mock/scaffold run.** This validates the Engram joint-benchmark harness with the");
            builder.AppendLine("> TokenGate mock provider and simulated agent outcomes. It is **not** a measurement of");
            builder.AppendLine("> Engram's effect on a real coding agent and must not be quoted as one.");
            builder.AppendLine();
        }

        builder.AppendLine($"- Run label: {label}");
        builder.AppendLine($"- Generated at (UTC): {DateTimeOffset.UtcNow:yyyy-MM-ddTHH:mm:ssZ}");
        builder.AppendLine($"- Task set: {taskSet.Tasks.Count} tasks on `{taskSet.Repo}` at `{taskSet.Commit}`");
        builder.AppendLine($"- TokenGate request rows read: {requestRows}");
        builder.AppendLine($"- Outcome rows: {outcomes.Count}");
        builder.AppendLine($"- Matched E0/E1 pairs: {summary.Pairs}");
        builder.AppendLine($"- Unattributed request rows: {summary.UnattributedRequests}");
        builder.AppendLine($"- Missing-counterpart outcomes: {summary.MissingCounterpartPairs}");
        builder.AppendLine();
        builder.AppendLine("## Aggregate");
        builder.AppendLine();
        builder.AppendLine("| Metric | E0 | E1 | E1 vs E0 |");
        builder.AppendLine("|---|---|---|---|");
        builder.AppendLine(
            $"| Success rate | {summary.SuccessRateE0:P1} | {summary.SuccessRateE1:P1} | {Difference(summary.SuccessRateE1, summary.SuccessRateE0):+0.0;-0.0;0.0} pp |");
        builder.AppendLine(
            $"| Billed prompt tokens | {summary.TotalPromptTokensE0} | {summary.TotalPromptTokensE1} | {Reduction(summary.TotalPromptTokensE0, summary.TotalPromptTokensE1):P1} reduction |");
        builder.AppendLine(
            $"| Cached prompt tokens | {summary.TotalCachedPromptTokensE0} | {summary.TotalCachedPromptTokensE1} | |");
        builder.AppendLine(
            $"| Completion tokens | {summary.TotalCompletionTokensE0} | {summary.TotalCompletionTokensE1} | |");
        builder.AppendLine(
            $"| Cost USD | {summary.TotalCostUsdE0:0.000000} | {summary.TotalCostUsdE1:0.000000} | {Reduction((double)summary.TotalCostUsdE0, (double)summary.TotalCostUsdE1):P1} reduction |");
        builder.AppendLine(
            $"| Calls | {summary.TotalCallsE0} | {summary.TotalCallsE1} | |");
        builder.AppendLine();
        builder.AppendLine("| Paired measure (n = " + summary.Pairs + ") | Mean | Median | 95% CI |");
        builder.AppendLine("|---|---|---|---|");
        builder.AppendLine(
            $"| Billed input-token reduction | {summary.InputTokenReduction.Mean:P1} | {summary.InputTokenReduction.Median:P1} | {summary.InputTokenReduction.CiLow:P1} to {summary.InputTokenReduction.CiHigh:P1} |");
        builder.AppendLine(
            $"| Cost reduction | {summary.CostReduction.Mean:P1} | {summary.CostReduction.Median:P1} | {summary.CostReduction.CiLow:P1} to {summary.CostReduction.CiHigh:P1} |");
        builder.AppendLine();
        builder.AppendLine("The confidence intervals are percentile bootstrap intervals over matched task/attempt");
        builder.AppendLine("pairs. With few pairs they are necessarily wide; report them as measured.");
        builder.AppendLine();
        builder.AppendLine("## Per task");
        builder.AppendLine();
        builder.AppendLine(
            "| Task | Category | Success E0 / E1 | Billed input tokens E0 / E1 | Cached input E0 / E1 | Cost USD E0 / E1 | Calls E0 / E1 | Wall s E0 / E1 |");
        builder.AppendLine("|---|---|---|---|---|---|---|---|");
        var tasksById = taskSet.Tasks.ToDictionary(task => task.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var task in taskSet.Tasks)
        {
            var e0 = summary.PerTask.FirstOrDefault(row =>
                row.TaskId.Equals(task.Id, StringComparison.OrdinalIgnoreCase) && row.Condition == "E0");
            var e1 = summary.PerTask.FirstOrDefault(row =>
                row.TaskId.Equals(task.Id, StringComparison.OrdinalIgnoreCase) && row.Condition == "E1");
            var category = tasksById[task.Id].Category;
            builder.AppendLine(
                $"| {EscapeMarkdown(task.Id)} | {EscapeMarkdown(category)} | " +
                $"{FormatSuccess(e0)} / {FormatSuccess(e1)} | " +
                $"{e0?.PromptTokens.ToString(CultureInfo.InvariantCulture) ?? "n/a"} / {e1?.PromptTokens.ToString(CultureInfo.InvariantCulture) ?? "n/a"} | " +
                $"{e0?.CachedPromptTokens.ToString(CultureInfo.InvariantCulture) ?? "n/a"} / {e1?.CachedPromptTokens.ToString(CultureInfo.InvariantCulture) ?? "n/a"} | " +
                $"{FormatCost(e0)} / {FormatCost(e1)} | " +
                $"{e0?.Calls.ToString(CultureInfo.InvariantCulture) ?? "n/a"} / {e1?.Calls.ToString(CultureInfo.InvariantCulture) ?? "n/a"} | " +
                $"{FormatWall(e0)} / {FormatWall(e1)} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Claim wording template");
        builder.AppendLine();
        if (mock)
        {
            builder.AppendLine("This mock/scaffold report cannot fill the claim template. Only a real recorded run may use:");
            builder.AppendLine();
            builder.AppendLine(
                "> On N coding tasks in repo R using agent A and model M, enabling Engram changed billed " +
                "input tokens by X% (95% CI a-b) with task success S1 vs S2.");
            builder.AppendLine();
            builder.AppendLine("Keep the measured CI and both success rates in the same sentence.");
        }
        else
        {
            builder.AppendLine(
                $"> On {summary.Tasks} coding tasks in repo `{taskSet.Repo}` using the recorded agent/model, " +
                $"enabling Engram changed billed input tokens by {summary.InputTokenReduction.Mean:P1} " +
                $"(95% CI {summary.InputTokenReduction.CiLow:P1} to {summary.InputTokenReduction.CiHigh:P1}) " +
                $"with task success {summary.SuccessRateE0:P1} vs {summary.SuccessRateE1:P1}.");
            builder.AppendLine();
            builder.AppendLine("Fill in the agent and model only from a real recorded run, and keep the CI and success");
            builder.AppendLine("rates in the same sentence. A mock/scaffold report must never be used as evidence.");
        }
        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    private static string FormatSuccess(EngramTaskConditionSummary? row) =>
        row is null
            ? "n/a"
            : $"{row.Successes}/{row.Runs} ({row.SuccessRate:P0})";

    private static string FormatCost(EngramTaskConditionSummary? row) =>
        row is null ? "n/a" : row.CostUsd.ToString("0.000000", CultureInfo.InvariantCulture);

    private static string FormatWall(EngramTaskConditionSummary? row) =>
        row is null ? "n/a" : row.MeanWallTimeSeconds.ToString("0.000", CultureInfo.InvariantCulture);

    private static double Rate(IReadOnlyList<EngramOutcome> outcomes) =>
        outcomes.Count == 0 ? 0d : (double)outcomes.Count(outcome => outcome.Success) / outcomes.Count;

    private static double Reduction(double baseline, double condition) =>
        baseline <= 0d ? 0d : (baseline - condition) / baseline;

    private static string Difference(double condition, double baseline) =>
        ((condition - baseline) * 100d).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture);

    private static EngramDistribution Distribution(
        IReadOnlyList<double> values,
        int bootstrapIterations,
        int seed)
    {
        if (values.Count == 0)
        {
            return new EngramDistribution(0, 0d, 0d, 0d, 0d);
        }

        var sorted = values.OrderBy(value => value).ToList();
        var mean = sorted.Average();
        var median = Percentile(sorted, 0.5d);
        var iterations = Math.Max(1, bootstrapIterations);
        var random = new Random(seed);
        var means = new double[iterations];
        var sample = new double[sorted.Count];
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            double total = 0d;
            for (var index = 0; index < sample.Length; index++)
            {
                sample[index] = sorted[random.Next(sorted.Count)];
                total += sample[index];
            }

            means[iteration] = total / sample.Length;
        }

        Array.Sort(means);
        return new EngramDistribution(
            sorted.Count,
            mean,
            median,
            Percentile(means, 0.025d),
            Percentile(means, 0.975d));
    }

    private static double Percentile(IReadOnlyList<double> sorted, double percentile)
    {
        if (sorted.Count == 0)
        {
            return 0d;
        }

        if (sorted.Count == 1)
        {
            return sorted[0];
        }

        var position = percentile * (sorted.Count - 1);
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);
        if (lower == upper)
        {
            return sorted[lower];
        }

        var fraction = position - lower;
        return sorted[lower] + ((sorted[upper] - sorted[lower]) * fraction);
    }

    private static string? ConditionFromApp(string? app)
    {
        if (string.IsNullOrWhiteSpace(app))
        {
            return null;
        }

        var trimmed = app.Trim();
        if (trimmed.Equals("engram-E0", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("E0", StringComparison.OrdinalIgnoreCase))
        {
            return "E0";
        }

        if (trimmed.Equals("engram-E1", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("E1", StringComparison.OrdinalIgnoreCase))
        {
            return "E1";
        }

        return null;
    }

    private static string? ConditionFromTags(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags))
        {
            return null;
        }

        foreach (var raw in tags.Split([',', ';', ' ', '|'], StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Trim();
            if (token.Equals("engram-E0", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("condition=E0", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("condition:E0", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("E0", StringComparison.OrdinalIgnoreCase))
            {
                return "E0";
            }

            if (token.Equals("engram-E1", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("condition=E1", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("condition:E1", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("E1", StringComparison.OrdinalIgnoreCase))
            {
                return "E1";
            }
        }

        return null;
    }

    private static string? NormalizeCondition(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Equals("E0", StringComparison.OrdinalIgnoreCase))
        {
            return "E0";
        }

        return trimmed.Equals("E1", StringComparison.OrdinalIgnoreCase) ? "E1" : null;
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.IndexOf(',') >= 0 ||
               value.IndexOf('"') >= 0 ||
               value.IndexOf('\n') >= 0 ||
               value.IndexOf('\r') >= 0
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }

    private static string EscapeMarkdown(string value) =>
        value.Replace("|", "\\|", StringComparison.Ordinal);

    private static List<List<string>> ReadCsv(string path)
    {
        var text = File.ReadAllText(path);
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (inQuotes)
            {
                if (character == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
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
                case '\n':
                    row.Add(field.ToString().TrimEnd('\r'));
                    field.Clear();
                    rows.Add(row);
                    row = [];
                    break;
                case '\r':
                    break;
                default:
                    field.Append(character);
                    break;
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }

    private sealed class EngramTaskSetDocument
    {
        public int Version { get; set; }

        public string? Repo { get; set; }

        public string? Commit { get; set; }

        public List<EngramTaskDocument>? Tasks { get; set; }
    }

    private sealed class EngramTaskDocument
    {
        public string? Id { get; set; }

        public string? Title { get; set; }

        public string? Category { get; set; }

        public string? Prompt { get; set; }

        public string? SuccessCriteria { get; set; }
    }
}
