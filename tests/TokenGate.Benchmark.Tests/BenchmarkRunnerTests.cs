using FluentAssertions;
using TokenGate.Benchmark;

namespace TokenGate.Benchmark.Tests;

public sealed class BenchmarkRunnerTests
{
    [Fact]
    public void Exact_cache_reuses_identical_requests()
    {
        var runner = Runner();
        var requests = WorkloadGenerator.Generate(101, WorkloadGenerator.SupportFaq).Take(200).ToList();

        var run = runner.Run(WorkloadGenerator.SupportFaq, requests, BenchmarkConditions.Get("C1"), 101);

        run.Requests.Count(request => request.ExactHit).Should().BeGreaterThan(0);
        run.Requests.Where(request => request.ExactHit).Should().OnlyContain(request => request.CostUsd == 0m);
        run.Requests.Where(request => request.ExactHit).Should().OnlyContain(request => request.AnswerMatch);
    }

    [Fact]
    public void Semantic_cache_reuses_paraphrases_without_false_reuse()
    {
        var runner = Runner();
        var requests = WorkloadGenerator.Generate(101, WorkloadGenerator.SupportFaq).Take(400).ToList();

        var run = runner.Run(WorkloadGenerator.SupportFaq, requests, BenchmarkConditions.Get("C2"), 101);

        run.Requests.Count(request => request.SemanticHit).Should().BeGreaterThan(0);
        run.Requests.Should().OnlyContain(request => request.AnswerMatch);
    }

    [Fact]
    public void All_features_reduce_cost_against_passthrough()
    {
        var runner = Runner();
        var requests = WorkloadGenerator.Generate(101, WorkloadGenerator.SupportFaq).Take(300).ToList();

        var baseline = runner.Run(WorkloadGenerator.SupportFaq, requests, BenchmarkConditions.Get("C0"), 101);
        var all = runner.Run(WorkloadGenerator.SupportFaq, requests, BenchmarkConditions.Get("C5"), 101);

        all.Requests.Sum(request => request.CostUsd)
            .Should().BeLessThan(baseline.Requests.Sum(request => request.CostUsd));
        all.Requests.Count(request => request.ExactHit || request.SemanticHit).Should().BeGreaterThan(0);
        all.Requests.Should().OnlyContain(request => request.AnswerMatch);
    }

    [Fact]
    public void Passthrough_always_uses_the_premium_deployment()
    {
        var runner = Runner();
        var requests = WorkloadGenerator.Generate(101, WorkloadGenerator.SupportFaq).Take(20).ToList();

        var run = runner.Run(WorkloadGenerator.SupportFaq, requests, BenchmarkConditions.Get("C0"), 101);

        run.Requests.Should().OnlyContain(request => request.Deployment == "mock-large");
        run.Requests.Should().OnlyContain(request => request.CacheStatus == "BYPASS");
    }

    [Fact]
    public void Routing_sends_extraction_to_the_cheap_model_and_reasoning_to_premium()
    {
        var runner = Runner();
        var requests = WorkloadGenerator.Generate(101, WorkloadGenerator.MixedEnterprise);
        var extraction = requests.Where(request => request.Headers.GetValueOrDefault("x-tg-tags") == "extraction").Take(10);
        var reasoning = requests.Where(request => request.Headers.GetValueOrDefault("x-tg-tags") == "reasoning").Take(10);
        var sample = extraction.Concat(reasoning).ToList();

        var run = runner.Run(WorkloadGenerator.MixedEnterprise, sample, BenchmarkConditions.Get("C3"), 101);

        run.Requests.Where(request => request.Index < 400)
            .Should().OnlyContain(request => request.Deployment == "mock-small");
        run.Requests.Where(request => request.Index >= 800)
            .Should().OnlyContain(request => request.Deployment == "mock-large");
    }

    [Fact]
    public void Trimming_reduces_prompt_tokens_for_chat_history()
    {
        var runner = Runner();
        var requests = WorkloadGenerator.Generate(101, WorkloadGenerator.MixedEnterprise)
            .Where(request => request.AnswerKey.StartsWith("chat-", StringComparison.Ordinal))
            .Take(100)
            .ToList();

        var baseline = runner.Run(WorkloadGenerator.MixedEnterprise, requests, BenchmarkConditions.Get("C0"), 101);
        var trimmed = runner.Run(WorkloadGenerator.MixedEnterprise, requests, BenchmarkConditions.Get("C4"), 101);

        trimmed.Requests.Sum(request => request.TrimmedPromptTokens)
            .Should().BeLessThan(baseline.Requests.Sum(request => request.PromptTokens));
    }

    [Fact]
    public void Answer_key_parser_round_trips_the_simulated_label()
    {
        BenchmarkRunner.ParseAnswerKey("Answer[faq-7] some text").Should().Be("faq-7");
        BenchmarkRunner.ParseAnswerKey("not a modeled answer").Should().BeEmpty();
        BenchmarkRunner.ParseAnswerKey(null).Should().BeEmpty();
    }

    internal static BenchmarkRunner Runner() =>
        new(Path.Combine(RepositoryRoot(), "src", "TokenGate.Api", "appsettings.json"));

    internal static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TokenGate.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not find the repository root from the test output directory.");
    }
}
