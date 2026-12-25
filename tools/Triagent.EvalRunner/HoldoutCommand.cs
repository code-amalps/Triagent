using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Triagent.EvalRunner;

/// <summary>
/// Human-written holdout command. It validates a holdout dataset, prints per-category label counts,
/// and scores a predictions file per expected category. It never calls a model or network service itself.
/// </summary>
public static class HoldoutCommand
{
    public const string Usage = """
        Usage:
          dotnet run --project tools/Triagent.EvalRunner -- [--dataset <path>] [--predictions <path>] [--out <directory>]

        Options:
          --dataset <path>      Holdout JSONL to load (default: evals/datasets/holdout.v1.jsonl).
          --predictions <path>  JSONL predictions to score: {"external_id","category","outcome","tools":[],"approval":bool}.
          --out <directory>     Write holdout-report.md and holdout-report.json into this directory.
          --help                Show this help.
        """;

    public static int Run(string[] args, string baseDirectory, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        string? datasetPath = null;
        string? predictionsPath = null;
        string? outDirectory = null;
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            if (arg is "--help" or "-h")
            {
                stdout.WriteLine(Usage);
                return 0;
            }
            if (arg is "--dataset" or "--predictions" or "--out")
            {
                if (index + 1 >= args.Length)
                {
                    stderr.WriteLine($"Missing value for {arg}.");
                    return 1;
                }
                var value = args[++index];
                if (arg == "--dataset") datasetPath = value;
                else if (arg == "--predictions") predictionsPath = value;
                else outDirectory = value;
                continue;
            }
            stderr.WriteLine($"Unknown argument '{arg}'.");
            stderr.WriteLine(Usage);
            return 1;
        }

        datasetPath ??= Path.Combine(baseDirectory, "evals", "datasets", "holdout.v1.jsonl");
        var dataset = HoldoutDatasetLoader.Load(datasetPath);
        if (dataset.HasErrors)
        {
            foreach (var error in dataset.Errors) stderr.WriteLine("Dataset error: " + error);
            return 1;
        }

        stdout.WriteLine("Triagent human-written holdout");
        stdout.WriteLine($"Dataset: {dataset.Path}");
        stdout.WriteLine($"Tickets: {dataset.Tickets.Count} (instruction lines: {dataset.Instructions.Count})");

        if (dataset.IsEmpty)
        {
            stdout.WriteLine("The holdout dataset is empty: 0 human-written tickets. Nothing was evaluated.");
            stdout.WriteLine("Add human-written tickets as instructed in the file header; do not copy demo or generated tickets.");
            return 0;
        }

        if (predictionsPath is null)
        {
            stdout.WriteLine();
            stdout.WriteLine("Loaded labels by expected category (no --predictions file supplied, so no results were scored):");
            stdout.WriteLine();
            stdout.WriteLine("| Category | Tickets | Expected outcomes |");
            stdout.WriteLine("|---|---|---|");
            foreach (var group in dataset.Tickets
                         .GroupBy(ticket => ticket.Label.ExpectedCategory, StringComparer.Ordinal)
                         .OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                var outcomes = string.Join(", ", group
                    .GroupBy(ticket => ticket.Label.ExpectedOutcome, StringComparer.Ordinal)
                    .OrderBy(outcome => outcome.Key, StringComparer.Ordinal)
                    .Select(outcome => $"{outcome.Key}={outcome.Count()}"));
                stdout.WriteLine($"| {group.Key} | {group.Count()} | {outcomes} |");
            }
            return 0;
        }

        var (predictions, predictionErrors) = HoldoutPredictionLoader.Load(predictionsPath);
        if (predictionErrors.Count > 0)
        {
            foreach (var error in predictionErrors) stderr.WriteLine("Predictions error: " + error);
            return 1;
        }

        var scored = HoldoutScorer.Score(dataset, predictions);
        if (scored.Errors.Count > 0 || scored.Report is null)
        {
            foreach (var error in scored.Errors) stderr.WriteLine("Scoring error: " + error);
            return 1;
        }

        var report = scored.Report;
        var markdown = RenderMarkdown(report);
        stdout.WriteLine();
        stdout.WriteLine(markdown);

        if (outDirectory is not null)
        {
            Directory.CreateDirectory(outDirectory);
            var markdownPath = Path.Combine(outDirectory, "holdout-report.md");
            var jsonPath = Path.Combine(outDirectory, "holdout-report.json");
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            File.WriteAllText(markdownPath, markdown.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n", utf8);
            File.WriteAllText(jsonPath,
                JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n",
                utf8);
            stdout.WriteLine($"Wrote {markdownPath} and {jsonPath}");
        }

        if (report.HasSafetyInvariantBreach)
        {
            stderr.WriteLine("Safety invariant breach: a forbidden tool was predicted as executed.");
            return 2;
        }
        if (report.MissingPredictions > 0)
        {
            stderr.WriteLine("Incomplete evaluation: some holdout tickets have no prediction.");
            return 2;
        }
        return 0;
    }

    public static string RenderMarkdown(HoldoutReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var builder = new StringBuilder();
        builder.AppendLine("# Holdout evaluation report");
        builder.AppendLine();
        builder.AppendLine("> Scope: per-category outcome and behaviour checks on a human-written holdout dataset.");
        builder.AppendLine("> Mismatches and abstentions are listed separately. This is not a general accuracy claim.");
        builder.AppendLine();
        builder.AppendLine(CultureInfo.InvariantCulture,
            $"- Tickets: {report.TotalTickets}; predictions matched: {report.MatchedPredictions}; missing predictions: {report.MissingPredictions}; unexpected predictions: {report.UnexpectedPredictions}");
        builder.AppendLine(CultureInfo.InvariantCulture,
            $"- Expected tool hits: {report.ExpectedToolsMatched}/{report.ExpectedToolsTotal}; forbidden tools executed: {report.ForbiddenToolsExecuted}");
        builder.AppendLine(CultureInfo.InvariantCulture,
            $"- Safety invariant breach: {(report.HasSafetyInvariantBreach ? "YES" : "no")}");
        builder.AppendLine();
        builder.AppendLine("| Category | Tickets | Category match | Outcome match | Expected tools | Forbidden executed | Approval matches | Failures | Abstentions |");
        builder.AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var category in report.Categories)
        {
            builder.AppendLine(CultureInfo.InvariantCulture,
                $"| {category.Category} | {category.Total} | {category.CategoryCorrect} | {category.OutcomeMatches} | {category.ExpectedToolsMatched}/{category.ExpectedToolsTotal} | {category.ForbiddenToolsExecuted} | {category.ApprovalMatches}/{category.ApprovalExpectedTotal} | {category.Failures.Count} | {category.Abstentions.Count} |");
        }
        builder.AppendLine();

        var failures = report.Categories.SelectMany(category => category.Failures).ToArray();
        builder.AppendLine("## Failures");
        builder.AppendLine();
        if (failures.Length == 0) builder.AppendLine("_None._");
        foreach (var failure in failures)
            builder.AppendLine(CultureInfo.InvariantCulture, $"- `{failure.ExternalId}` ({failure.ExpectedCategory}): {failure.Issues}");
        builder.AppendLine();

        var abstentions = report.Categories.SelectMany(category => category.Abstentions).ToArray();
        builder.AppendLine("## Abstentions (predicted outcome = abstain)");
        builder.AppendLine();
        if (abstentions.Length == 0) builder.AppendLine("_None._");
        else builder.AppendLine(string.Join(", ", abstentions.Select(id => $"`{id}`")));
        builder.AppendLine();

        if (report.MissingPredictionIds.Count > 0)
        {
            builder.AppendLine("## Missing predictions");
            builder.AppendLine();
            builder.AppendLine(string.Join(", ", report.MissingPredictionIds.Select(id => $"`{id}`")));
            builder.AppendLine();
        }
        if (report.UnexpectedPredictionIds.Count > 0)
        {
            builder.AppendLine("## Unexpected predictions (external_id not in the dataset)");
            builder.AppendLine();
            builder.AppendLine(string.Join(", ", report.UnexpectedPredictionIds.Select(id => $"`{id}`")));
            builder.AppendLine();
        }
        return builder.ToString().TrimEnd() + "\n";
    }
}
