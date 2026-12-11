using System.Text.Json;
using FluentAssertions;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Core.Tests;

public sealed class SemanticEligibilityTests
{
    private static readonly CacheOptions Options = new()
    {
        Enabled = true,
        SemanticEnabled = true,
        MaxTemperature = 0.2,
        SemanticMaxTurns = 4,
        SemanticExcludeTools = true,
        SemanticExcludeResponseFormat = true
    };

    [Fact]
    public void Semantic_cache_is_disabled_by_default_or_when_exact_cache_is_ineligible()
    {
        var request = Request("How do I reset my password?", temperature: 0);
        SemanticEligibility.IsEligible(new CacheOptions { SemanticEnabled = false }, request, null)
            .Should().BeFalse();

        SemanticEligibility.IsEligible(Options, Request("reset password", temperature: 0.9), null)
            .Should().BeFalse();
    }

    [Fact]
    public void Requests_with_tools_or_response_format_are_excluded_by_default()
    {
        var withTools = Request("How do I reset my password?", temperature: 0);
        withTools.Tools = [JsonSerializer.SerializeToElement(new { type = "function", name = "lookup" })];
        SemanticEligibility.IsEligible(Options, withTools, null).Should().BeFalse();

        var withFormat = Request("Return a JSON answer.", temperature: 0);
        withFormat.ResponseFormat = JsonSerializer.SerializeToElement(new { type = "json_object" });
        SemanticEligibility.IsEligible(Options, withFormat, null).Should().BeFalse();
    }

    [Fact]
    public void Conversation_turn_limit_is_enforced()
    {
        var request = Request("reset password", temperature: 0);
        request.Messages.Insert(0, ChatMessage.Text("system", "You are a support agent."));
        for (var i = 0; i < 5; i++)
        {
            request.Messages.Add(ChatMessage.Text("user", $"question {i}"));
            request.Messages.Add(ChatMessage.Text("assistant", $"answer {i}"));
        }

        SemanticEligibility.IsEligible(Options, request, null).Should().BeFalse();
    }

    [Fact]
    public void Scope_changes_with_the_system_prompt_and_tools_but_not_the_user_turn()
    {
        var first = Request("How do I reset my password?", temperature: 0);
        first.Messages.Insert(0, ChatMessage.Text("system", "You are a support agent."));
        var second = Request("How do I reset my password?", temperature: 0);
        second.Messages.Insert(0, ChatMessage.Text("system", "You are a billing agent."));
        var third = Request("How do I change my password?", temperature: 0);
        third.Messages.Insert(0, ChatMessage.Text("system", "You are a support agent."));

        var firstScope = SemanticEligibility.BuildScope(first);
        SemanticEligibility.BuildScope(first).Should().Be(firstScope);
        SemanticEligibility.BuildScope(second).Should().NotBe(firstScope);
        SemanticEligibility.BuildScope(third).Should().Be(firstScope);

        first.Tools = [JsonSerializer.SerializeToElement(new { type = "function", name = "lookup" })];
        SemanticEligibility.BuildScope(first).Should().NotBe(firstScope);
    }

    [Fact]
    public void Scope_includes_conversation_history_but_not_the_last_user_turn()
    {
        var first = Request("How do I reset my password?", temperature: 0);
        first.Messages.Insert(0, ChatMessage.Text("assistant", "I can help with account access."));
        var second = Request("How do I change my password?", temperature: 0);
        second.Messages.Insert(0, ChatMessage.Text("assistant", "I can help with account access."));
        var differentHistory = Request("How do I reset my password?", temperature: 0);
        differentHistory.Messages.Insert(0, ChatMessage.Text("assistant", "Here is your order status."));

        var firstScope = SemanticEligibility.BuildScope(first);
        SemanticEligibility.BuildScope(second).Should().Be(firstScope);
        SemanticEligibility.BuildScope(differentHistory).Should().NotBe(firstScope);
        SemanticEligibility.BuildScope(first, "mock-large").Should().NotBe(firstScope);
    }

    [Fact]
    public void Per_route_thresholds_override_the_default_case_insensitively()
    {
        var options = new CacheOptions
        {
            SemanticThreshold = 0.9,
            SemanticThresholds = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                ["mock-small"] = 0.75
            }
        };

        options.GetSemanticThreshold("mock-small").Should().Be(0.75);
        options.GetSemanticThreshold("Mock-Small").Should().Be(0.75);
        options.GetSemanticThreshold("mock-large").Should().Be(0.9);
        options.GetSemanticThreshold(null).Should().Be(0.9);
    }

    [Fact]
    public void Numeric_guard_conflicts_when_only_one_side_has_numbers()
    {
        var number = SemanticGuard.ExtractNumericSignature("cancel order 100");
        number.Should().NotBeEmpty();
        SemanticGuard.Conflicts(number, string.Empty).Should().BeTrue();
        SemanticGuard.Conflicts(string.Empty, number).Should().BeTrue();
        SemanticGuard.Conflicts(string.Empty, string.Empty).Should().BeFalse();
    }

    private static ChatRequest Request(string text, double temperature) => new()
    {
        Model = "mock-small",
        Temperature = temperature,
        Messages = [ChatMessage.Text("user", text)]
    };
}
