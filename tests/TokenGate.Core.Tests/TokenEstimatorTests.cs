using FluentAssertions;
using TokenGate.Core.Models;
using TokenGate.Core.Tokens;

namespace TokenGate.Core.Tests;

public sealed class TokenEstimatorTests
{
    [Fact]
    public void Empty_text_estimates_zero_tokens()
    {
        TokenEstimator.Estimate("").Should().Be(0);
        TokenEstimator.Estimate(null).Should().Be(0);
    }

    [Fact]
    public void Estimate_is_deterministic_and_positive()
    {
        var first = TokenEstimator.Estimate("one two three four");
        var second = TokenEstimator.Estimate("one two three four");

        first.Should().Be(second);
        first.Should().Be(6); // 4 words * 1.3, rounded up
    }

    [Fact]
    public void Prompt_estimate_includes_roles_and_messages()
    {
        var request = new ChatRequest
        {
            Messages =
            [
                ChatMessage.Text("system", "You are helpful."),
                ChatMessage.Text("user", "What is the capital of France?")
            ]
        };

        TokenEstimator.EstimatePrompt(request).Should().BeGreaterThan(4);
    }
}
