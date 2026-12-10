using FluentAssertions;
using TokenGate.Evaluation.Evaluation;

namespace TokenGate.Evaluation.Tests;

public sealed class JudgeRubricTests
{
    [Fact]
    public void Parses_a_valid_score()
    {
        var ok = JudgeRubric.TryParse(
            """{"correctness":5,"helpfulness":4,"groundedness":3,"reasoning":"clear"}""",
            out var score,
            out var error);

        ok.Should().BeTrue(error);
        score.Correctness.Should().Be(5);
        score.Helpfulness.Should().Be(4);
        score.Groundedness.Should().Be(3);
        score.Reasoning.Should().Be("clear");
    }

    [Fact]
    public void Accepts_null_groundedness_when_no_context_was_supplied()
    {
        var ok = JudgeRubric.TryParse(
            """{"correctness":4,"helpfulness":4,"groundedness":null,"reasoning":"ok"}""",
            out var score,
            out var error);

        ok.Should().BeTrue(error);
        score.Groundedness.Should().BeNull();
    }

    [Theory]
    [InlineData("```json\n{\"correctness\":5,\"helpfulness\":4}\n```", "invalid JSON")]
    [InlineData("{\"correctness\":5,\"helpfulness\":4} here is why", "invalid JSON")]
    [InlineData("{\"correctness\":5,\"helpfulness\":4,\"extra\":1}", "unknown key")]
    [InlineData("{\"correctness\":6,\"helpfulness\":4}", "invalid correctness")]
    [InlineData("{\"correctness\":0,\"helpfulness\":4}", "invalid correctness")]
    [InlineData("{\"helpfulness\":4}", "invalid correctness")]
    [InlineData("{\"correctness\":5,\"helpfulness\":\"4\"}", "invalid helpfulness")]
    [InlineData("{\"correctness\":5,\"helpfulness\":4.5}", "invalid helpfulness")]
    [InlineData("{\"correctness\":5,\"helpfulness\":4,\"groundedness\":9}", "invalid groundedness")]
    [InlineData("{\"correctness\":5,\"helpfulness\":4,\"reasoning\":7}", "reasoning must be a string")]
    [InlineData("[1,2,3]", "must be an object")]
    [InlineData("", "empty response")]
    public void Rejects_non_strict_payloads(string content, string expectedError)
    {
        var ok = JudgeRubric.TryParse(content, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain(expectedError);
    }

    [Fact]
    public void Builds_a_system_message_that_marks_judge_calls_for_mock_detection()
    {
        var request = JudgeRubric.BuildRequest("judge-model", "prompt", "response", hasContext: true);

        request.Model.Should().Be("judge-model");
        request.Temperature.Should().Be(0);
        request.Messages[0].GetText().Should().Contain(JudgeRubric.Marker);
        request.Messages[0].GetText().Should().Contain(JudgeRubric.Version);
        request.Messages[1].GetText().Should().Contain("\"hasContext\":true");
    }
}
