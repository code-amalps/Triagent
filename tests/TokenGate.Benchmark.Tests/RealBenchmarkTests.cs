using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Benchmark;
using TokenGate.Evaluation.Evaluation;

namespace TokenGate.Benchmark.Tests;

public sealed class RealBenchmarkTests
{
    private static readonly string Root = BenchmarkRunnerTests.RepositoryRoot();

    [Fact]
    public void Projection_resolves_aliases_and_includes_served_and_judge_cost()
    {
        var options = Options(perWorkload: 2, maxCost: 0.50m);

        var projection = RealBenchmark.Project(Root, options);

        projection.Lines.Should().HaveCount(6);
        projection.Lines.Should().OnlyContain(line => line.Requests == 2);
        projection.ServedWorstCaseUsd.Should().BeGreaterThan(0m);
        projection.JudgeWorstCaseUsd.Should().BeGreaterThan(0m);
        projection.TotalWorstCaseUsd.Should().BeApproximately(
            projection.ServedWorstCaseUsd + projection.JudgeWorstCaseUsd,
            0.0000001m);
        projection.Lines.Where(line => line.Condition == "C0").Should().OnlyContain(line => line.Model == "tg-premium");
        projection.Lines.Where(line => line.Condition == "C5").Should().OnlyContain(line => line.Model == "tg-auto");
    }

    [Fact]
    public void Judge_must_be_distinct_from_served_models()
    {
        var options = Options(perWorkload: 1, maxCost: 1m) with { JudgeModel = "tg-premium" };

        var act = () => RealBenchmark.ValidateOptions(options);

        act.Should().Throw<InvalidOperationException>().WithMessage("*distinct*");
    }

    [Fact]
    public async Task Run_records_served_and_judged_rows_and_writes_spot_check_files()
    {
        using var temp = new TempDirectory();
        var handler = new FakeChatHandler();
        using var client = new HttpClient(handler);
        var options = Options(perWorkload: 1, maxCost: 5m) with { OutputDirectory = temp.Path };

        var exitCode = await RealBenchmark.RunAsync(Root, options, client, new StringWriter());

        exitCode.Should().Be(0);
        handler.Requests.Should().Be(12); // 3 workloads * 2 conditions * (served + judge)
        File.Exists(Path.Combine(temp.Path, "real-run.csv")).Should().BeTrue();
        File.Exists(Path.Combine(temp.Path, "real-run.md")).Should().BeTrue();
        File.Exists(Path.Combine(temp.Path, "real-observations.jsonl")).Should().BeTrue();
        File.Exists(Path.Combine(temp.Path, "real-spot-check.csv")).Should().BeTrue();

        var csv = File.ReadAllText(Path.Combine(temp.Path, "real-run.csv"));
        csv.Should().Contain("judgeCorrectness");
        csv.Should().Contain(",mock-small,ok,4,5,,");
        var spotCheck = ParseCsvRecords(File.ReadAllText(Path.Combine(temp.Path, "real-spot-check.csv")));
        spotCheck.Should().HaveCount(7); // header + 6 observations
        spotCheck[0].Should().Contain(column => column == "humanCorrectness");
    }

    [Fact]
    public async Task Resume_skips_rows_that_already_completed()
    {
        using var temp = new TempDirectory();
        var firstHandler = new FakeChatHandler();
        using var firstClient = new HttpClient(firstHandler);
        var options = Options(perWorkload: 1, maxCost: 5m) with { OutputDirectory = temp.Path };
        await RealBenchmark.RunAsync(Root, options, firstClient, new StringWriter());
        firstHandler.Requests.Should().Be(12);

        var secondHandler = new FakeChatHandler();
        using var secondClient = new HttpClient(secondHandler);
        await RealBenchmark.RunAsync(
            Root,
            options with { Resume = true },
            secondClient,
            new StringWriter());

        secondHandler.Requests.Should().Be(0);
    }

    [Fact]
    public async Task Cap_stops_before_sending_when_projection_exceeds_the_limit()
    {
        using var temp = new TempDirectory();
        var handler = new FakeChatHandler();
        using var client = new HttpClient(handler);
        var options = Options(perWorkload: 1, maxCost: 0.0000001m) with { OutputDirectory = temp.Path };

        var exitCode = await RealBenchmark.RunAsync(Root, options, client, new StringWriter());

        exitCode.Should().Be(0);
        handler.Requests.Should().Be(0);
        var csv = File.ReadAllText(Path.Combine(temp.Path, "real-run.csv"));
        csv.Should().Contain("cap-reached");
    }

    [Fact]
    public async Task Spot_check_sheet_is_capped_at_fifty_sampled_rows()
    {
        using var temp = new TempDirectory();
        var handler = new FakeChatHandler();
        using var client = new HttpClient(handler);
        var options = Options(perWorkload: 9, maxCost: 20m) with { OutputDirectory = temp.Path };

        await RealBenchmark.RunAsync(Root, options, client, new StringWriter());

        var spotCheck = ParseCsvRecords(File.ReadAllText(Path.Combine(temp.Path, "real-spot-check.csv")));
        spotCheck.Should().HaveCount(51); // header + 50 rows
        spotCheck.Skip(1).Select(row => row[0] + row[1] + row[2])
            .Should().OnlyHaveUniqueItems();
        spotCheck.Should().OnlyContain(row => row.Count == 16);
    }

    private static List<List<string>> ParseCsvRecords(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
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
                    field.Append(c);
                }

                continue;
            }

            if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (c == '\n')
            {
                row.Add(field.ToString().TrimEnd('\r'));
                field.Clear();
                rows.Add(row);
                row = [];
            }
            else if (c != '\r')
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }

    [Fact]
    public void Spot_check_analysis_computes_agreement_from_filled_human_scores()
    {
        using var temp = new TempDirectory();
        var sheet = Path.Combine(temp.Path, "real-spot-check.csv");
        File.WriteAllText(
            sheet,
            "workload,condition,index,model,prompt,response,judgeModel,judgeStatus," +
            "judgeCorrectness,judgeHelpfulness,judgeGroundedness," +
            "humanCorrectness,humanHelpfulness,humanGroundedness,humanAgrees,notes\n" +
            "w1,C0,1,m,p,r,j,ok,4,5,,4,4,,,\n" +
            "w1,C0,2,m,p,r,j,ok,4,5,,2,5,,,disagree\n" +
            "w1,C0,3,m,p,r,j,ok,4,5,,,,,,blank\n");

        var summary = RealBenchmark.AnalyzeSpotCheck(sheet);

        summary.TotalRows.Should().Be(3);
        summary.EvaluatedRows.Should().Be(2);
        summary.AgreedRows.Should().Be(1);
        summary.AgreementRate.Should().BeApproximately(0.5d, 1e-9);
        summary.MeanAbsoluteCorrectnessDifference.Should().BeApproximately(1d, 1e-9);
        summary.MeanAbsoluteHelpfulnessDifference.Should().BeApproximately(0.5d, 1e-9);
    }

    private static RealBenchmark.Options Options(int perWorkload, decimal maxCost) =>
        new(
            "http://localhost:8080/v1",
            "tg_live_test",
            "tg-premium",
            "tg-auto",
            "mock-small",
            maxCost,
            perWorkload,
            MaxOutputTokens: 32);

    private sealed class FakeChatHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            var isJudge = body.Contains(JudgeRubric.Marker, StringComparison.Ordinal);
            var content = isJudge
                ? "{\"correctness\":4,\"helpfulness\":5,\"groundedness\":null,\"reasoning\":\"ok\"}"
                : "simulated answer";
            var payload = JsonSerializer.Serialize(new
            {
                id = "chatcmpl-test",
                @object = "chat.completion",
                created = 1,
                model = "m",
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        message = new { role = "assistant", content },
                        finish_reason = "stop"
                    }
                },
                usage = new { prompt_tokens = 10, completion_tokens = 5, total_tokens = 15 }
            });
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            response.Headers.Add("x-tg-cost-usd", "0.000001");
            return response;
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "tokengate-real-bench-" + Guid.NewGuid().ToString("N")[..8]);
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
