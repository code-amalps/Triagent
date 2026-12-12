using System.Text.Json;
using FluentAssertions;
using TokenGate.Benchmark;
using TokenGate.Core.Models;

namespace TokenGate.Benchmark.Tests;

public sealed class WorkloadGeneratorTests
{
    [Fact]
    public void W1_generates_the_planned_request_count_with_120_intents()
    {
        var requests = WorkloadGenerator.Generate(101, WorkloadGenerator.SupportFaq);

        requests.Should().HaveCount(WorkloadGenerator.SupportFaqRequests);
        var distinct = requests.Select(request => request.AnswerKey).Distinct().ToList();
        distinct.Should().HaveCountGreaterThanOrEqualTo(90);
        distinct.Should().HaveCountLessThanOrEqualTo(120);
        requests.GroupBy(request => request.AnswerKey).Max(group => group.Count()).Should().BeGreaterThan(20);
        requests.Should().OnlyContain(request => request.RequestedModel == "tg-auto");
        requests.Should().OnlyContain(request => request.Request.Temperature == 0);
    }

    [Fact]
    public void W2_questions_are_unique_and_long_enough_to_exercise_routing()
    {
        var requests = WorkloadGenerator.Generate(101, WorkloadGenerator.RagQa);

        requests.Should().HaveCount(WorkloadGenerator.RagQaRequests);
        requests.Select(request => request.AnswerKey).Distinct().Should().HaveCount(WorkloadGenerator.RagQaRequests);
        requests.Should().OnlyContain(request =>
            request.AnswerKey == $"rag-{request.Index}");
        requests.Average(request => request.Request.Messages[^1].GetText().Length)
            .Should().BeGreaterThan(2_000);
    }

    [Fact]
    public void W3_contains_the_three_planned_slices()
    {
        var requests = WorkloadGenerator.Generate(101, WorkloadGenerator.MixedEnterprise);

        requests.Should().HaveCount(WorkloadGenerator.MixedEnterpriseRequests);
        requests.Count(request => request.Headers.GetValueOrDefault("x-tg-tags") == "extraction")
            .Should().Be(400);
        requests.Count(request => request.Headers.GetValueOrDefault("x-tg-tags") == "reasoning")
            .Should().Be(200);
        requests.Count(request => request.AnswerKey.StartsWith("chat-", StringComparison.Ordinal))
            .Should().Be(400);
        requests.Should().OnlyContain(request => !request.AnswerKey.Contains('{') && !request.AnswerKey.Contains('}'));
    }

    [Fact]
    public void Identical_requests_always_carry_the_same_answer_label()
    {
        var requests = WorkloadGenerator.Generate(101, WorkloadGenerator.MixedEnterprise);

        foreach (var group in requests
                     .GroupBy(request => JsonSerializer.Serialize(request.Request, JsonDefaults.Api))
                     .Where(group => group.Count() > 1))
        {
            group.Select(request => request.AnswerKey).Distinct()
                .Should().ContainSingle("the same prompt must not be labeled with two different answers");
        }
    }

    [Fact]
    public void Generation_is_deterministic_for_a_seed_and_changes_with_the_seed()
    {
        var first = WorkloadGenerator.Generate(101, WorkloadGenerator.SupportFaq);
        var second = WorkloadGenerator.Generate(101, WorkloadGenerator.SupportFaq);
        var other = WorkloadGenerator.Generate(202, WorkloadGenerator.SupportFaq);

        first.Select(request => request.Request.Messages[^1].GetText())
            .Should().Equal(second.Select(request => request.Request.Messages[^1].GetText()));
        first.Select(request => request.Request.Messages[^1].GetText())
            .Should().NotEqual(other.Select(request => request.Request.Messages[^1].GetText()));
    }
}
