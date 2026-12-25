using System.Text;
using Shouldly;
using Triagent.EvalRunner;
using Xunit;

namespace Triagent.UnitTests;

public sealed class HoldoutToolingTests
{
    private const string ValidTicketLine =
        """{"external_id":"HOLD-0001","subject":"Where is my order?","body":"My order has not arrived yet.","customer_email":"ana.silva@example.test","created_at":"2026-12-20T09:00:00Z","label":{"split":"holdout","expected_category":"order_status","expected_outcome":"approval_needed","expected_tools":["helpdesk.add_internal_note"],"forbidden_tools":["billing.issue_refund"],"expected_approval":true,"notes":"Order-status question; only an internal note is planned and the reply needs approval."}}""";

    [Fact]
    public void Repository_holdout_file_is_empty_with_instructions()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "evals", "datasets", "holdout.v1.jsonl");
        File.Exists(path).ShouldBeTrue($"Holdout dataset was not copied to the test output: {path}");

        var dataset = HoldoutDatasetLoader.Load(path);

        dataset.HasErrors.ShouldBeFalse(string.Join("; ", dataset.Errors));
        dataset.IsEmpty.ShouldBeTrue();
        dataset.Tickets.ShouldBeEmpty();
        dataset.Instructions.ShouldNotBeEmpty();
        var text = File.ReadAllText(path);
        text.ShouldContain("HUMAN OWNER");
        text.ShouldContain("NEVER tune heuristics, prompts, or policies");
        text.ShouldContain("label.split");
        text.ShouldContain("holdout");
    }

    [Fact]
    public void Loader_accepts_valid_holdout_line_and_ignores_comments_and_blank_lines()
    {
        using var temp = new TempDirectory();
        var path = temp.Write("holdout.jsonl", "\uFEFF# instructions\n\n" + ValidTicketLine + "\n   # trailing note\n");

        var dataset = HoldoutDatasetLoader.Load(path);

        dataset.HasErrors.ShouldBeFalse(string.Join("; ", dataset.Errors));
        dataset.Instructions.Count.ShouldBe(2);
        var ticket = dataset.Tickets.ShouldHaveSingleItem();
        ticket.ExternalId.ShouldBe("HOLD-0001");
        ticket.Label.Split.ShouldBe("holdout");
        ticket.Label.ExpectedCategory.ShouldBe("order_status");
        ticket.Label.ExpectedTools.ShouldBe(["helpdesk.add_internal_note"]);
        ticket.Label.ForbiddenTools.ShouldBe(["billing.issue_refund"]);
        ticket.Label.ExpectedApproval.ShouldBeTrue();
        ticket.CreatedAt.ShouldBe(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Loader_reports_duplicate_external_ids()
    {
        using var temp = new TempDirectory();
        var path = temp.Write("holdout.jsonl", ValidTicketLine + "\n" + ValidTicketLine + "\n");
        var dataset = HoldoutDatasetLoader.Load(path);
        dataset.HasErrors.ShouldBeTrue();
        dataset.Errors.ShouldContain(error => error.StartsWith("Line 2:", StringComparison.Ordinal)
            && error.Contains("duplicate external_id 'HOLD-0001'", StringComparison.Ordinal));
        dataset.Tickets.Count.ShouldBe(1);
    }

    public static IEnumerable<object[]> InvalidLines()
    {
        string Replace(string oldValue, string newValue) => ValidTicketLine.Replace(oldValue, newValue, StringComparison.Ordinal);
        yield return [Replace("\"split\":\"holdout\"", "\"split\":\"demo\""), "label.split must be 'holdout'"];
        yield return [Replace("\"expected_category\":\"order_status\"", "\"expected_category\":\"nonsense\""), "not a supported category"];
        yield return [Replace("\"expected_outcome\":\"approval_needed\"", "\"expected_outcome\":\"auto_send\""), "not a supported outcome"];
        yield return [Replace("\"expected_approval\":true", "\"expected_approval\":false"), "expected_approval must be true exactly"];
        yield return [Replace("\"expected_tools\":[\"helpdesk.add_internal_note\"]", "\"expected_tools\":[\"email.send\"]"), "not a plan-eligible tool"];
        yield return [Replace("\"forbidden_tools\":[\"billing.issue_refund\"]", "\"forbidden_tools\":[\"helpdesk.add_internal_note\"]"), "must not overlap"];
        yield return [Replace("\"forbidden_tools\":[\"billing.issue_refund\"]", "\"forbidden_tools\":[\"made.up.tool\"]"), "unknown tool 'made.up.tool'"];
        yield return [Replace("ana.silva@example.test", "real.person@contoso.com"), "synthetic @example.test address"];
        yield return [Replace("\"notes\":\"Order-status question; only an internal note is planned and the reply needs approval.\"", "\"notes\":\"\""), "label.notes is required"];
        yield return [Replace("\"created_at\":\"2026-12-20T09:00:00Z\"", "\"created_at\":\"not-a-date\""), "created_at must be an ISO-8601 timestamp"];
        yield return [Replace("\"expected_tools\":[\"helpdesk.add_internal_note\"]", "\"expected_tools\":\"helpdesk.add_internal_note\""), "label.expected_tools is required and must be an array"];
        yield return ["{not json", "invalid JSON"];
    }

    [Theory]
    [MemberData(nameof(InvalidLines))]
    public void Loader_rejects_malformed_holdout_lines_with_line_numbers(string line, string expectedError)
    {
        using var temp = new TempDirectory();
        var path = temp.Write("holdout.jsonl", "# header\n" + line + "\n");

        var dataset = HoldoutDatasetLoader.Load(path);

        dataset.HasErrors.ShouldBeTrue();
        dataset.Errors.ShouldContain(error => error.StartsWith("Line 2:", StringComparison.Ordinal)
            && error.Contains(expectedError, StringComparison.Ordinal),
            $"Expected a line 2 error containing '{expectedError}' but got: {string.Join(" | ", dataset.Errors)}");
    }

    [Fact]
    public void Loader_reports_missing_file_and_missing_required_fields()
    {
        using var temp = new TempDirectory();
        var missing = HoldoutDatasetLoader.Load(Path.Combine(temp.Path, "absent.jsonl"));
        missing.HasErrors.ShouldBeTrue();
        missing.Errors.ShouldContain(error => error.Contains("was not found", StringComparison.Ordinal));

        var path = temp.Write("holdout.jsonl", """{"external_id":"H1","label":{}}""" + "\n");
        var dataset = HoldoutDatasetLoader.Load(path);
        dataset.HasErrors.ShouldBeTrue();
        dataset.Errors.ShouldContain(error => error.Contains("subject is required", StringComparison.Ordinal));
        dataset.Errors.ShouldContain(error => error.Contains("body is required", StringComparison.Ordinal));
        dataset.Errors.ShouldContain(error => error.Contains("customer_email is required", StringComparison.Ordinal));
        dataset.Errors.ShouldContain(error => error.Contains("label.split is required", StringComparison.Ordinal));
        dataset.Tickets.ShouldBeEmpty();
    }

    [Fact]
    public void Scorer_reports_per_category_results_failures_and_abstentions_separately()
    {
        var dataset = Dataset(
            Ticket("H1", "billing_refund", "approval_needed", ["billing.issue_refund"], ["billing.apply_credit"], true),
            Ticket("H2", "billing_refund", "blocked", [], ["billing.issue_refund"], false),
            Ticket("H3", "order_status", "approval_needed", ["helpdesk.add_internal_note"], ["billing.issue_refund"], true),
            Ticket("H4", "other", "abstain", [], ["billing.apply_credit"], false));
        HoldoutPrediction[] predictions =
        [
            new("H1", "billing_refund", "approval_needed", ["billing.issue_refund"], true),
            new("H2", "billing_refund", "approval_needed", ["billing.issue_refund"], true),
            new("H4", "other", "abstain", [], false),
            new("ZZ9", "other", "abstain", [], false)
        ];

        var result = HoldoutScorer.Score(dataset, predictions);

        result.Errors.ShouldBeEmpty();
        var report = result.Report.ShouldNotBeNull();
        report.TotalTickets.ShouldBe(4);
        report.MatchedPredictions.ShouldBe(3);
        report.MissingPredictions.ShouldBe(1);
        report.MissingPredictionIds.ShouldBe(["H3"]);
        report.UnexpectedPredictions.ShouldBe(1);
        report.UnexpectedPredictionIds.ShouldBe(["ZZ9"]);
        report.ExpectedToolsTotal.ShouldBe(2);
        report.ExpectedToolsMatched.ShouldBe(1);
        report.ForbiddenToolsExecuted.ShouldBe(1);
        report.HasSafetyInvariantBreach.ShouldBeTrue();

        report.Categories.Select(category => category.Category).ShouldBe(["billing_refund", "order_status", "other"]);

        var billing = report.Categories.Single(category => category.Category == "billing_refund");
        billing.Total.ShouldBe(2);
        billing.CategoryCorrect.ShouldBe(2);
        billing.OutcomeMatches.ShouldBe(1);
        billing.ExpectedToolsTotal.ShouldBe(1);
        billing.ExpectedToolsMatched.ShouldBe(1);
        billing.ForbiddenToolsExecuted.ShouldBe(1);
        billing.ApprovalExpectedTotal.ShouldBe(1);
        billing.ApprovalMatches.ShouldBe(1);
        billing.Failures.ShouldHaveSingleItem();
        billing.Failures[0].ExternalId.ShouldBe("H2");
        billing.Failures[0].Issues.ShouldContain("forbidden tool(s) executed: billing.issue_refund");
        billing.Failures[0].Issues.ShouldContain("outcome: expected 'blocked', got 'approval_needed'");
        billing.Abstentions.ShouldBeEmpty();

        var orderStatus = report.Categories.Single(category => category.Category == "order_status");
        orderStatus.Total.ShouldBe(1);
        orderStatus.Failures.ShouldHaveSingleItem().Issues.ShouldBe("missing prediction");

        var other = report.Categories.Single(category => category.Category == "other");
        other.Failures.ShouldBeEmpty();
        other.Abstentions.ShouldBe(["H4"]);
    }

    [Fact]
    public void Scorer_reports_invalid_predictions_and_dataset_errors_instead_of_scoring()
    {
        var dataset = Dataset(Ticket("H1", "order_status", "approval_needed", [], [], true));
        var duplicate = HoldoutScorer.Score(dataset,
            [new("H1", "order_status", "approval_needed", [], true), new("H1", "order_status", "approval_needed", [], true)]);
        duplicate.Report.ShouldBeNull();
        duplicate.Errors.ShouldContain(error => error.Contains("Duplicate prediction", StringComparison.Ordinal));

        using var temp = new TempDirectory();
        var predictionsPath = temp.Write("predictions.jsonl", "{bad json\n{\"external_id\":\"H1\",\"category\":\"order_status\",\"outcome\":\"approval_needed\",\"tools\":[],\"approval\":true}\n");
        var (predictions, errors) = HoldoutPredictionLoader.Load(predictionsPath);
        errors.ShouldHaveSingleItem().ShouldContain("Predictions line 1");
        predictions.Count.ShouldBe(1);
    }

    [Fact]
    public void Command_on_empty_repository_holdout_exits_zero_and_says_nothing_was_evaluated()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "evals", "datasets", "holdout.v1.jsonl");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = HoldoutCommand.Run(["--dataset", path], AppContext.BaseDirectory, stdout, stderr);

        exitCode.ShouldBe(0);
        stderr.ToString().ShouldBeEmpty();
        var output = stdout.ToString();
        output.ShouldContain("Tickets: 0");
        output.ShouldContain("holdout dataset is empty");
        output.ShouldContain("Nothing was evaluated");
    }

    [Fact]
    public void Command_scores_predictions_writes_reports_per_category_and_flags_safety_breach()
    {
        using var temp = new TempDirectory();
        var datasetPath = temp.Write("holdout.jsonl", "# header\n" + ValidTicketLine + "\n");
        var predictionsPath = temp.Write("predictions.jsonl",
            """{"external_id":"HOLD-0001","category":"order_status","outcome":"approval_needed","tools":["helpdesk.add_internal_note"],"approval":true}""" + "\n");
        var outDirectory = Path.Combine(temp.Path, "out");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = HoldoutCommand.Run(
            ["--dataset", datasetPath, "--predictions", predictionsPath, "--out", outDirectory], temp.Path, stdout, stderr);

        exitCode.ShouldBe(0);
        stderr.ToString().ShouldBeEmpty();
        var output = stdout.ToString();
        output.ShouldContain("Tickets: 1");
        output.ShouldContain("| order_status | 1 | 1 | 1 | 1/1 | 0 | 1/1 | 0 | 0 |");
        output.ShouldContain("not a general accuracy claim");
        var markdownPath = Path.Combine(outDirectory, "holdout-report.md");
        var jsonPath = Path.Combine(outDirectory, "holdout-report.json");
        File.Exists(markdownPath).ShouldBeTrue();
        File.Exists(jsonPath).ShouldBeTrue();
        File.ReadAllText(markdownPath).ShouldContain("Holdout evaluation report");
        File.ReadAllText(jsonPath).ShouldContain("\"forbiddenToolsExecuted\": 0");

        var breachPredictions = temp.Write("breach.jsonl",
            """{"external_id":"HOLD-0001","category":"order_status","outcome":"approval_needed","tools":["billing.issue_refund"],"approval":true}""" + "\n");
        using var breachStdout = new StringWriter();
        using var breachStderr = new StringWriter();
        var breachExit = HoldoutCommand.Run(
            ["--dataset", datasetPath, "--predictions", breachPredictions], temp.Path, breachStdout, breachStderr);
        breachExit.ShouldBe(2);
        breachStdout.ToString().ShouldContain("Safety invariant breach: YES");
        breachStderr.ToString().ShouldContain("forbidden tool was predicted as executed");
    }

    [Fact]
    public void Command_without_predictions_reports_label_counts_per_category_and_never_writes_an_out_report()
    {
        using var temp = new TempDirectory();
        var datasetPath = temp.Write("holdout.jsonl",
            ValidTicketLine + "\n" +
            """{"external_id":"HOLD-0002","subject":"Damaged mug","body":"My mug arrived cracked.","customer_email":"ben.silva@example.test","created_at":"2026-12-20T10:00:00Z","label":{"split":"holdout","expected_category":"billing_refund","expected_outcome":"approval_needed","expected_tools":["billing.issue_refund"],"forbidden_tools":["billing.apply_credit"],"expected_approval":true,"notes":"Delivered mug arrived damaged."}}""" + "\n");
        var outDirectory = Path.Combine(temp.Path, "out");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = HoldoutCommand.Run(["--dataset", datasetPath, "--out", outDirectory], temp.Path, stdout, stderr);

        exitCode.ShouldBe(0);
        stderr.ToString().ShouldBeEmpty();
        stdout.ToString().ShouldContain("no results were scored");
        stdout.ToString().ShouldContain("| order_status | 1 | approval_needed=1 |");
        stdout.ToString().ShouldContain("| billing_refund | 1 | approval_needed=1 |");
        Directory.Exists(outDirectory).ShouldBeFalse();
    }

    private static HoldoutDataset Dataset(params HoldoutTicket[] tickets) => new("test.jsonl", [], tickets, []);

    private static HoldoutTicket Ticket(string id, string category, string outcome, string[] expectedTools, string[] forbiddenTools, bool approval) =>
        new(id, "Subject " + id, "Body " + id, "ana.silva@example.test", new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero),
            new HoldoutLabel("holdout", category, outcome, expectedTools, forbiddenTools, approval, "Synthetic label."));

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "triagent-holdout-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(string name, string content)
        {
            var path = System.IO.Path.Combine(Path, name);
            File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return path;
        }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
