using FluentAssertions;
using Microsoft.Extensions.Options;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;
using TokenGate.Core.Providers;
using TokenGate.Providers.Mock;

namespace TokenGate.Providers.Tests;

public sealed class MockProviderTests
{
    private readonly MockProvider _provider = new(Options.Create(new MockProviderOptions
    {
        DefaultLatencyMs = 0,
        TokenPerWord = 1.3,
        StreamChunkDelayMs = 0
    }));

    [Fact]
    public async Task Completion_is_deterministic_for_the_same_prompt()
    {
        var call = CreateCall("Hello there");

        var first = await _provider.CompleteAsync(call, CancellationToken.None);
        var second = await _provider.CompleteAsync(call, CancellationToken.None);

        first.Choices[0].Message.GetText().Should().Be(second.Choices[0].Message.GetText());
        first.Usage!.TotalTokens.Should().Be(second.Usage!.TotalTokens);
    }

    [Fact]
    public async Task Completion_reports_positive_token_usage()
    {
        var response = await _provider.CompleteAsync(CreateCall("Count these words please"), CancellationToken.None);

        response.Usage.Should().NotBeNull();
        response.Usage!.PromptTokens.Should().BeGreaterThan(0);
        response.Usage.CompletionTokens.Should().BeGreaterThan(0);
        response.Usage.TotalTokens.Should().Be(response.Usage.PromptTokens + response.Usage.CompletionTokens);
    }

    [Fact]
    public async Task Streaming_emits_content_and_final_usage_when_requested()
    {
        var request = new ChatRequest
        {
            Model = "mock-small",
            Stream = true,
            StreamOptions = new StreamOptions { IncludeUsage = true },
            Messages = [ChatMessage.Text("user", "stream a few words for me")]
        };

        var chunks = new List<ChatCompletionChunk>();
        await foreach (var chunk in _provider.StreamAsync(
            new ProviderCall(request, new DeploymentConfig { Model = "mock-small" }, new Dictionary<string, string>()),
            CancellationToken.None))
        {
            chunks.Add(chunk);
        }

        chunks.Should().NotBeEmpty();
        chunks.SelectMany(c => c.Choices).Select(c => c.Delta.Content)
            .Where(c => c is not null).Should().NotBeEmpty();
        chunks[^1].Choices[0].FinishReason.Should().Be("stop");
        chunks[^1].Usage.Should().NotBeNull();
    }

    [Fact]
    public async Task Injected_error_status_is_honoured()
    {
        var call = CreateCall("Hello", new Dictionary<string, string> { ["x-tg-mock-status"] = "429" });

        var act = () => _provider.CompleteAsync(call, CancellationToken.None);

        await act.Should().ThrowAsync<ProviderException>()
            .Where(ex => ex.StatusCode == 429 && ex.IsTransient);
    }

    [Fact]
    public async Task Call_counter_increments_per_call()
    {
        var before = _provider.CallCount;
        await _provider.CompleteAsync(CreateCall("one"), CancellationToken.None);
        await _provider.CompleteAsync(CreateCall("two"), CancellationToken.None);

        _provider.CallCount.Should().Be(before + 2);
    }

    private static ProviderCall CreateCall(string prompt, Dictionary<string, string>? headers = null)
    {
        var request = new ChatRequest
        {
            Model = "mock-small",
            Messages = [ChatMessage.Text("user", prompt)]
        };
        return new ProviderCall(
            request,
            new DeploymentConfig { Model = "mock-small", Deployment = "mock-small" },
            headers ?? new Dictionary<string, string>());
    }
}
