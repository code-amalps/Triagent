using FluentAssertions;
using TokenGate.Benchmark;

namespace TokenGate.Benchmark.Tests;

public sealed class EngramBenchmarkTests
{
    private static readonly string Root = BenchmarkRunnerTests.RepositoryRoot();

    [Fact]
    public void Example_task_set_loads_and_validates()
    {
        var path = Path.Combine(Root, "bench", "engram", "tasks", "tasks.example.json");

        var taskSet = EngramBenchmark.LoadTaskSet(path);

        taskSet.Version.Should().Be(1);
        taskSet.Repo.Should().Be("code-amalps/Triagent");
        taskSet.Commit.Should().NotBeNullOrWhiteSpace();
        taskSet.Tasks.Should().HaveCount(12);
        taskSet.Tasks.Select(task => task.Id).Should().OnlyHaveUniqueItems();
        taskSet.Tasks.Select(task => task.Category).Distinct().Should().BeSubsetOf(
            new[] { "bug-fix", "feature", "refactor", "explain-code" });
    }

    [Fact]
    public void Validation_rejects_wrong_count_duplicate_ids_and_bad_categories()
    {
        var tasks = new List<EngramTask>
        {
            Task("t01"),
            Task("t01", category: "unknown")
        };

        var errors = EngramBenchmark.ValidateTaskSet(new EngramTaskSet(1, "repo", "abc", tasks));

        errors.Should().Contain(error => error.Contains("between 10 and 20"));
        errors.Should().Contain(error => error.Contains("duplicate task id"));
        errors.Should().Contain(error => error.Contains("invalid category"));
    }

    [Fact]
    public void Validation_requires_frozen_repo_commit_and_task_fields()
    {
        var tasks = Enumerable.Range(1, 10)
            .Select(index => index == 1
                ? new EngramTask("t01", "", "bug-fix", "", "")
                : Task($"t{index:00}"))
            .ToList();

        var errors = EngramBenchmark.ValidateTaskSet(new EngramTaskSet(1, "", "", tasks));

        errors.Should().Contain(error => error.Contains("repo is required"));
        errors.Should().Contain(error => error.Contains("commit is required"));
        errors.Should().Contain(error => error.Contains("needs a title"));
        errors.Should().Contain(error => error.Contains("needs a verbatim prompt"));
        errors.Should().Contain(error => error.Contains("needs successCriteria"));
    }

    [Fact]
    public void Requests_attribute_condition_from_app_or_tags_and_task_from_tags()
    {
        var e1 = new EngramRequestRow(
            "r1", "k1", "engram-E1", "engram-scaffold", "engram,task=t03,attempt=2",
            100, 20, 10, 0.01m, "mock-small", "MISS", null);
        var e0FromTags = new EngramRequestRow(
            "r2", "k2", "demo", null, "engram,E0,task=t04",
            50, 10, 0, 0.005m, "mock-small", "HIT-EXACT", null);
        var unrelated = new EngramRequestRow(
            "r3", "k3", "other", null, "demo",
            50, 10, 0, 0.005m, "mock-small", "MISS", null);

        EngramBenchmark.AttributeRequest(e1).Should().BeEquivalentTo(
            new EngramAttributedRequest(
                "r1", "E1", "t03", 2, 100, 20, 10, 0.01m, "mock-small", "MISS", null));
        var e0 = EngramBenchmark.AttributeRequest(e0FromTags);
        e0.Should().NotBeNull();
        e0!.Condition.Should().Be("E0");
        e0.TaskId.Should().Be("t04");
        e0.Attempt.Should().Be(1);
        EngramBenchmark.AttributeRequest(unrelated).Should().BeNull();
    }

    [Fact]
    public void Request_csv_reader_handles_quotes_bom_and_case_insensitive_headers()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "requests.csv");
        File.WriteAllText(
            path,
            "\uFEFFid,keyId,app,feature,tags,promptTokens,completionTokens,cachedPromptTokens," +
            "costUsd,servedDeployment,cacheStatus,createdAt\n" +
            "r1,k1,engram-E0,engram-scaffold,\"engram,task=t01,attempt=1\",120,30,5,0.0012,mock-small,HIT-EXACT,2026-12-17T10:00:00Z\n");

        var rows = EngramBenchmark.ReadRequestCsv(path);

        rows.Should().ContainSingle();
        rows[0].PromptTokens.Should().Be(120);
        rows[0].CostUsd.Should().Be(0.0012m);
        rows[0].Tags.Should().Be("engram,task=t01,attempt=1");
        rows[0].CreatedAt.Should().NotBeNull();
    }

    [Fact]
    public void Outcome_csv_reader_rejects_duplicate_condition_rows()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "outcomes.csv");
        File.WriteAllText(
            path,
            "taskId,condition,attempt,success,wallTimeSeconds,notes\n" +
            "t01,E0,1,true,3.5,ok\n" +
            "t01,E0,1,false,4.5,dup\n");

        var act = () => EngramBenchmark.ReadOutcomeCsv(path);

        act.Should().Throw<InvalidOperationException>().WithMessage("*duplicate*");
    }

    [Fact]
    public void Report_pairs_outcomes_and_requests_and_writes_markdown_csv_and_json()
    {
        using var temp = new TempDirectory();
        var taskSet = BuildTaskSet(10);
        var outcomes = new List<EngramOutcome>();
        var requests = new List<EngramAttributedRequest>();
        for (var index = 0; index < taskSet.Tasks.Count; index++)
        {
            var task = taskSet.Tasks[index];
            outcomes.Add(new EngramOutcome(task.Id, "E0", 1, true, 10d, null));
            outcomes.Add(new EngramOutcome(task.Id, "E1", 1, true, 8d, null));
            var basePrompt = 100L + (index * 10L);
            var e1Prompt = basePrompt / 2;
            requests.Add(new EngramAttributedRequest(
                $"e0-{index}", "E0", task.Id, 1, basePrompt, 20, 0, 0.01m, "mock-small", "MISS", null));
            requests.Add(new EngramAttributedRequest(
                $"e1-{index}", "E1", task.Id, 1, e1Prompt, 10, 0, 0.005m, "mock-small", "MISS", null));
        }

        var summary = EngramBenchmark.BuildReport(taskSet, requests, outcomes, 200, 7);

        summary.Tasks.Should().Be(10);
        summary.Pairs.Should().Be(10);
        summary.UnattributedRequests.Should().Be(0);
        summary.MissingCounterpartPairs.Should().Be(0);
        summary.InputTokenReduction.Samples.Should().Be(10);
        summary.InputTokenReduction.Mean.Should().BeApproximately(0.5d, 1e-9);
        summary.InputTokenReduction.Median.Should().BeApproximately(0.5d, 1e-9);
        summary.InputTokenReduction.CiLow.Should().BeApproximately(0.5d, 1e-9);
        summary.InputTokenReduction.CiHigh.Should().BeApproximately(0.5d, 1e-9);
        summary.CostReduction.Mean.Should().BeApproximately(0.5d, 1e-9);
        summary.SuccessRateE0.Should().Be(1d);
        summary.TotalPromptTokensE0.Should().Be(requests.Where(r => r.Condition == "E0").Sum(r => r.PromptTokens));
        summary.TotalCallsE0.Should().Be(10);

        var output = Path.Combine(temp.Path, "report");
        EngramBenchmark.WriteReport(
            output,
            taskSet,
            [],
            requests,
            outcomes,
            summary,
            "unit test mock",
            mock: true);

        File.Exists(Path.Combine(output, "report.md")).Should().BeTrue();
        File.Exists(Path.Combine(output, "summary.json")).Should().BeTrue();
        File.Exists(Path.Combine(output, "per-task.csv")).Should().BeTrue();
        File.Exists(Path.Combine(output, "pairs.csv")).Should().BeTrue();
        File.Exists(Path.Combine(output, "requests-by-condition.csv")).Should().BeTrue();
        var markdown = File.ReadAllText(Path.Combine(output, "report.md"));
        markdown.Should().Contain("Mock/scaffold run");
        markdown.Should().Contain("not** a measurement");
        markdown.Should().Contain("| t01 |");
        markdown.Should().Contain("50.0%");
        markdown.Should().Contain("cannot fill the claim template");
        markdown.Should().Contain("On N coding tasks");
        markdown.Should().NotContain("On 10 coding tasks");
        var json = File.ReadAllText(Path.Combine(output, "summary.json"));
        json.Should().Contain("\"mock\": true");
        json.Should().Contain("\"pairs\": 10");
    }

    [Fact]
    public void Report_exposes_missing_counterparts_unattributed_rows_and_wide_ci()
    {
        using var temp = new TempDirectory();
        var taskSet = BuildTaskSet(10);
        var outcomes = new List<EngramOutcome>
        {
            new("t01", "E0", 1, true, 10d, null),
            new("t01", "E1", 1, true, 9d, null),
            new("t02", "E0", 1, true, 10d, null),
            new("t03", "E0", 1, true, 10d, null),
            new("t03", "E1", 1, true, 10d, null)
        };
        var requests = new List<EngramAttributedRequest>
        {
            new("r1", "E0", "t01", 1, 100, 10, 0, 0.01m, "mock-small", "MISS", null),
            new("r2", "E1", "t01", 1, 75, 10, 0, 0.0075m, "mock-small", "MISS", null),
            new("r3", "E0", "t03", 1, 100, 10, 0, 0.01m, "mock-small", "MISS", null),
            new("r4", "E1", "t03", 1, 25, 10, 0, 0.0025m, "mock-small", "MISS", null),
            new("r5", "E0", "t99", 1, 50, 5, 0, 0.001m, "mock-small", "MISS", null)
        };

        var summary = EngramBenchmark.BuildReport(taskSet, requests, outcomes, 500, 42);
        var again = EngramBenchmark.BuildReport(taskSet, requests, outcomes, 500, 42);

        summary.Pairs.Should().Be(2);
        summary.MissingCounterpartPairs.Should().Be(1);
        summary.UnattributedRequests.Should().Be(1);
        summary.InputTokenReduction.Mean.Should().BeApproximately(0.5d, 1e-9);
        summary.InputTokenReduction.CiLow.Should().BeLessThanOrEqualTo(0.5d);
        summary.InputTokenReduction.CiHigh.Should().BeGreaterThanOrEqualTo(0.5d);
        summary.InputTokenReduction.CiLow.Should().BeApproximately(0.25d, 0.05d);
        summary.InputTokenReduction.CiHigh.Should().BeApproximately(0.75d, 0.05d);
        again.InputTokenReduction.Should().Be(summary.InputTokenReduction);
    }

    [Fact]
    public void Report_rejects_outcomes_for_tasks_outside_the_task_set()
    {
        var taskSet = BuildTaskSet(10);
        var outcomes = new List<EngramOutcome>
        {
            new("unknown", "E0", 1, true, 1d, null)
        };

        var act = () => EngramBenchmark.BuildReport(taskSet, [], outcomes, 10, 1);

        act.Should().Throw<InvalidOperationException>().WithMessage("*not in the task set*");
    }

    private static EngramTask Task(string id, string category = "bug-fix") =>
        new(id, $"Title {id}", category, $"Prompt {id}", "Tests pass.");

    private static EngramTaskSet BuildTaskSet(int count)
    {
        var tasks = Enumerable.Range(1, count)
            .Select(index => Task($"t{index:00}"))
            .ToList();
        return new EngramTaskSet(1, "code-amalps/Triagent", "567cae66017911b247097d1a2c7e443b65b05737", tasks);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "tokengate-engram-tests-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
