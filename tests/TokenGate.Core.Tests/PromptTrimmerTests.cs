using FluentAssertions;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Core.Tests;

public sealed class PromptTrimmerTests
{
    private static PromptTrimmer Create(
        TrimmingOptions options,
        out TrimmingMetrics metrics)
    {
        metrics = new TrimmingMetrics();
        return new PromptTrimmer(options, metrics, tokensPerWord: 1d);
    }

    [Fact]
    public void Trimming_preserves_generation_parameters()
    {
        var options = new TrimmingOptions
        {
            Enabled = true,
            HistoryWindowEnabled = true,
            HistoryWindowMessages = 1,
            DedupeContextEnabled = true,
            StabilizeSystemPromptEnabled = true
        };
        var trimmer = Create(options, out _);
        var request = Request(
            ChatMessage.Text("user", "one"),
            ChatMessage.Text("assistant", "answer one"),
            ChatMessage.Text("user", "two"));
        request.N = 2;
        request.Logprobs = true;
        request.TopLogprobs = 3;
        request.Stop = System.Text.Json.JsonSerializer.SerializeToElement("END");

        var result = trimmer.Trim(request, "mock-small");

        result.Request.N.Should().Be(2);
        result.Request.Logprobs.Should().BeTrue();
        result.Request.TopLogprobs.Should().Be(3);
        result.Request.Stop!.Value.GetString().Should().Be("END");
    }

    [Fact]
    public void Disabled_trimmer_returns_the_original_request_unchanged()
    {
        var options = new TrimmingOptions { Enabled = false };
        var trimmer = Create(options, out var metrics);
        var request = Request(
            ChatMessage.Text("system", "policy"),
            ChatMessage.Text("user", "one"),
            ChatMessage.Text("user", "two"),
            ChatMessage.Text("user", "three"));

        var result = trimmer.Trim(request, "mock-small");

        result.Request.Should().BeSameAs(request);
        result.Changed.Should().BeFalse();
        result.TrimmedMessages.Should().Be(4);
        metrics.Snapshot().Calls.Should().Be(1);
    }

    [Fact]
    public void History_window_keeps_system_messages_and_the_latest_turns()
    {
        var options = new TrimmingOptions
        {
            Enabled = true,
            HistoryWindowEnabled = true,
            HistoryWindowMessages = 2,
            DedupeContextEnabled = false,
            StabilizeSystemPromptEnabled = false
        };
        var trimmer = Create(options, out var metrics);
        var request = Request(
            ChatMessage.Text("system", "policy"),
            ChatMessage.Text("user", "one"),
            ChatMessage.Text("assistant", "answer one"),
            ChatMessage.Text("user", "two"),
            ChatMessage.Text("assistant", "answer two"));

        var result = trimmer.Trim(request, "mock-small");

        result.Changed.Should().BeTrue();
        result.Request.Messages.Should().HaveCount(3);
        result.Request.Messages[0].Role.Should().Be("system");
        result.Request.Messages[1].GetText().Should().Be("two");
        result.Request.Messages[2].GetText().Should().Be("answer two");
        result.RemovedMessages.Should().Be(2);
        metrics.Snapshot().HistoryTrims.Should().Be(1);
    }

    [Fact]
    public void Duplicate_non_system_blocks_are_removed()
    {
        var options = new TrimmingOptions
        {
            Enabled = true,
            HistoryWindowEnabled = false,
            DedupeContextEnabled = true,
            StabilizeSystemPromptEnabled = false
        };
        var trimmer = Create(options, out var metrics);
        var request = Request(
            ChatMessage.Text("user", "same context"),
            ChatMessage.Text("assistant", "first answer"),
            ChatMessage.Text("user", " same   context "),
            ChatMessage.Text("user", "different context"));

        var result = trimmer.Trim(request, "mock-small");

        result.Request.Messages.Should().HaveCount(3);
        result.Request.Messages.Select(message => message.GetText())
            .Should().Equal("same context", "first answer", "different context");
        metrics.Snapshot().Deduped.Should().Be(1);
    }

    [Fact]
    public void System_prompt_is_moved_to_the_front_and_whitespace_normalized()
    {
        var options = new TrimmingOptions
        {
            Enabled = true,
            HistoryWindowEnabled = false,
            DedupeContextEnabled = false,
            StabilizeSystemPromptEnabled = true
        };
        var trimmer = Create(options, out var metrics);
        var request = Request(
            ChatMessage.Text("user", "question"),
            ChatMessage.Text("system", "  You are   a support agent.  "),
            ChatMessage.Text("assistant", "answer"));

        var result = trimmer.Trim(request, "mock-small");

        result.Request.Messages[0].Role.Should().Be("system");
        result.Request.Messages[0].GetText().Should().Be("You are a support agent.");
        result.Request.Messages[1].GetText().Should().Be("question");
        metrics.Snapshot().Stabilized.Should().Be(1);
    }

    [Fact]
    public void Max_token_cap_uses_the_route_override_and_default()
    {
        var options = new TrimmingOptions
        {
            Enabled = true,
            HistoryWindowEnabled = false,
            DedupeContextEnabled = false,
            StabilizeSystemPromptEnabled = false,
            MaxTokensCapEnabled = true,
            DefaultMaxTokens = 800,
            MaxTokensByRoute = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["mock-small"] = 200
            }
        };
        var trimmer = Create(options, out var metrics);

        var overridden = Request(ChatMessage.Text("user", "hello"));
        overridden.MaxTokens = 900;
        var overrideResult = trimmer.Trim(overridden, "mock-small");
        overrideResult.Request.MaxTokens.Should().Be(200);
        overrideResult.MaxTokensCapped.Should().BeTrue();

        var defaulted = Request(ChatMessage.Text("user", "hello"));
        var defaultResult = trimmer.Trim(defaulted, "mock-large");
        defaultResult.Request.MaxTokens.Should().Be(800);
        metrics.Snapshot().MaxTokensCapped.Should().Be(2);
    }

    [Fact]
    public void Tool_conversations_keep_history_and_duplicates()
    {
        var options = new TrimmingOptions
        {
            Enabled = true,
            HistoryWindowEnabled = true,
            HistoryWindowMessages = 1,
            DedupeContextEnabled = true,
            StabilizeSystemPromptEnabled = false
        };
        var trimmer = Create(options, out _);
        var request = Request(
            ChatMessage.Text("user", "one"),
            ChatMessage.Text("user", "one"),
            ChatMessage.Text("user", "two"));
        request.Tools = [System.Text.Json.JsonSerializer.SerializeToElement(new { type = "function", name = "lookup" })];

        var result = trimmer.Trim(request, "mock-small");

        result.Request.Messages.Should().HaveCount(3);
        result.RemovedMessages.Should().Be(0);
    }

    private static ChatRequest Request(params ChatMessage[] messages) => new()
    {
        Model = "mock-small",
        Temperature = 0,
        Messages = [.. messages]
    };
}
