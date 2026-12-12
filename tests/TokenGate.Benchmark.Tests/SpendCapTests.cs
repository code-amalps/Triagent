using FluentAssertions;
using TokenGate.Benchmark;

namespace TokenGate.Benchmark.Tests;

public sealed class SpendCapTests
{
    [Fact]
    public void Rejects_a_request_that_would_exceed_the_cap()
    {
        var cap = new SpendCap(0.10m);

        cap.CanAfford(0.04m).Should().BeTrue();
        cap.Charge(0.04m).Should().BeTrue();
        cap.Spent.Should().Be(0.04m);
        cap.CanAfford(0.07m).Should().BeFalse();
        cap.CanAfford(0.06m).Should().BeTrue();
    }

    [Fact]
    public void Never_spends_past_the_limit()
    {
        var cap = new SpendCap(0.10m);
        cap.Charge(0.09m).Should().BeTrue();
        cap.Charge(0.50m).Should().BeTrue();

        cap.Spent.Should().Be(0.10m);
        cap.IsExhausted.Should().BeTrue();
        cap.Charge(0.01m).Should().BeFalse();
        cap.Remaining.Should().Be(0m);
    }

    [Fact]
    public void Rejects_a_non_positive_limit()
    {
        var action = () => new SpendCap(0m);

        action.Should().Throw<ArgumentOutOfRangeException>();
    }
}

public sealed class BenchmarkReportTests
{
    [Fact]
    public void Writes_the_report_csvs_and_charts()
    {
        var runner = BenchmarkRunnerTests.Runner();
        var requests = WorkloadGenerator.Generate(101, WorkloadGenerator.SupportFaq).Take(80).ToList();
        var runs = new List<BenchSeedRun>
        {
            runner.Run(WorkloadGenerator.SupportFaq, requests, BenchmarkConditions.Get("C0"), 101),
            runner.Run(WorkloadGenerator.SupportFaq, requests, BenchmarkConditions.Get("C5"), 101)
        };
        var setup = new BenchmarkSetup(
            DateTimeOffset.UnixEpoch,
            ".NET test",
            "test OS",
            [101],
            [WorkloadGenerator.SupportFaq],
            "mock-large",
            0.60m,
            2.40m,
            0.15m,
            0.60m,
            0.95d);
        var directory = Path.Combine(Path.GetTempPath(), "tokengate-bench-report-" + Guid.NewGuid().ToString("N"));

        try
        {
            BenchmarkReport.Write(directory, runs, setup, 101);

            File.Exists(Path.Combine(directory, "REPORT.md")).Should().BeTrue();
            File.Exists(Path.Combine(directory, "bench-summary.csv")).Should().BeTrue();
            File.Exists(Path.Combine(directory, "bench-aggregate.csv")).Should().BeTrue();
            File.Exists(Path.Combine(directory, "bench-requests.csv")).Should().BeTrue();
            File.Exists(Path.Combine(directory, "charts", "cost-per-request.svg")).Should().BeTrue();

            var report = File.ReadAllText(Path.Combine(directory, "REPORT.md"));
            report.Should().Contain("# P9 benchmark report");
            report.Should().Contain("C5 all on");
            report.Should().Contain("## Limitations and threats to validity");

            var aggregate = File.ReadAllLines(Path.Combine(directory, "bench-aggregate.csv"));
            aggregate[0].Should().StartWith("workload,condition,name");
            aggregate.Should().HaveCount(3);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
