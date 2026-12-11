using System.Text.Json;
using Microsoft.Extensions.Options;
using TokenGate.Core.Models;
using TokenGate.Core.Providers;
using TokenGate.Core.Tokens;
using TokenGate.Core;

namespace TokenGate.Providers.Mock;

/// <summary>Configuration for the deterministic mock provider.</summary>
public sealed class MockProviderOptions
{
    public int DefaultLatencyMs { get; set; } = 20;

    public double TokenPerWord { get; set; } = TokenEstimator.DefaultTokensPerWord;

    public int StreamChunkDelayMs { get; set; }

    public int StreamChunkWords { get; set; } = 6;

    /// <summary>Simulated provider prompt-cache hits. Clamped to the prompt token count.</summary>
    public int CachedPromptTokens { get; set; }
}

/// <summary>
/// A deterministic provider for development, tests and benchmarks. It supports latency,
/// token counts, streaming and error injection through gateway headers.
/// </summary>
public sealed class MockProvider : IProvider
{
    public const string Type = "mock";

    private readonly MockProviderOptions _options;
    private long _callCount;

    public MockProvider(IOptions<MockProviderOptions> options)
    {
        _options = options.Value;
    }

    public string ProviderType => Type;

    /// <summary>Number of calls served since process start. Used by tests and benchmarks.</summary>
    public long CallCount => Interlocked.Read(ref _callCount);

    public async Task<ChatCompletionResponse> CompleteAsync(ProviderCall call, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _callCount);
        await ApplyLatencyAsync(call, cancellationToken);
        ThrowIfInjected(call);

        var answer = BuildAnswer(call);
        var promptTokens = TokenEstimator.EstimatePrompt(call.Request, _options.TokenPerWord);
        var completionTokens = TokenEstimator.Estimate(answer, _options.TokenPerWord);

        return new ChatCompletionResponse
        {
            Id = "chatcmpl-" + Ulid.NewUlid(),
            Created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Model = call.Deployment.Model ?? call.Request.Model,
            Choices =
            [
                new ChatChoice
                {
                    Index = 0,
                    Message = ChatMessage.Text("assistant", answer),
                    FinishReason = "stop"
                }
            ],
            Usage = BuildUsage(promptTokens, completionTokens),
            SystemFingerprint = "mock-fp"
        };
    }

    public async IAsyncEnumerable<ChatCompletionChunk> StreamAsync(
        ProviderCall call,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _callCount);
        await ApplyLatencyAsync(call, cancellationToken);
        ThrowIfInjected(call);

        var answer = BuildAnswer(call);
        var id = "chatcmpl-" + Ulid.NewUlid();
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var model = call.Deployment.Model ?? call.Request.Model;

        yield return new ChatCompletionChunk
        {
            Id = id,
            Created = created,
            Model = model,
            Choices = [new ChunkChoice { Index = 0, Delta = new ChatDelta { Role = "assistant" } }]
        };

        var words = answer.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var chunkWords = Math.Max(1, _options.StreamChunkWords);
        for (var offset = 0; offset < words.Length; offset += chunkWords)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_options.StreamChunkDelayMs > 0)
            {
                await Task.Delay(_options.StreamChunkDelayMs, cancellationToken);
            }

            var content = string.Join(' ', words.Skip(offset).Take(chunkWords));
            if (offset + chunkWords < words.Length)
            {
                content += " ";
            }

            yield return new ChatCompletionChunk
            {
                Id = id,
                Created = created,
                Model = model,
                Choices = [new ChunkChoice { Index = 0, Delta = new ChatDelta { Content = content } }]
            };
        }

        var promptTokens = TokenEstimator.EstimatePrompt(call.Request, _options.TokenPerWord);
        var completionTokens = TokenEstimator.Estimate(answer, _options.TokenPerWord);
        var includeUsage = call.Request.StreamOptions?.IncludeUsage == true;

        yield return new ChatCompletionChunk
        {
            Id = id,
            Created = created,
            Model = model,
            Choices = [new ChunkChoice { Index = 0, Delta = new ChatDelta(), FinishReason = "stop" }],
            Usage = includeUsage ? BuildUsage(promptTokens, completionTokens) : null
        };
    }

    private Usage BuildUsage(int promptTokens, int completionTokens)
    {
        var usage = new Usage
        {
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            TotalTokens = promptTokens + completionTokens
        };

        if (_options.CachedPromptTokens > 0)
        {
            usage.PromptTokensDetails = new PromptTokensDetails
            {
                CachedTokens = Math.Min(promptTokens, _options.CachedPromptTokens)
            };
        }

        return usage;
    }

    private string BuildAnswer(ProviderCall call)
    {
        if (call.GatewayHeaders.TryGetValue("x-tg-mock-answer", out var custom) && !string.IsNullOrWhiteSpace(custom))
        {
            return custom;
        }

        if (TryBuildJudgeAnswer(call) is { } judgeAnswer)
        {
            return judgeAnswer;
        }

        var prompt = call.Request.GetLastUserText().Trim();
        if (prompt.Length == 0)
        {
            return $"Mock response from {call.Deployment.Model ?? call.Deployment.Deployment ?? "mock"}.";
        }

        if (prompt.Length > 160)
        {
            prompt = prompt[..160] + "...";
        }

        return $"Mock answer from {call.Deployment.Model ?? call.Deployment.Deployment ?? "mock"}: {prompt}";
    }

    /// <summary>
    /// Deterministic judge output for development and tests. The larger mock deployment scores
    /// higher than the small one so seeded A/B comparisons show an explainable difference.
    /// Real deployments receive the normal provider path and real judge model.
    /// </summary>
    private static string? TryBuildJudgeAnswer(ProviderCall call)
    {
        var isJudge = call.Request.Messages.Any(message =>
            message.Role == "system" &&
            message.GetText().Contains("TOKENGATE_EVAL_JUDGE_V1", StringComparison.Ordinal));
        if (!isJudge)
        {
            return null;
        }

        var user = call.Request.GetLastUserText();
        var large = user.Contains("mock-large", StringComparison.OrdinalIgnoreCase);
        var small = user.Contains("mock-small", StringComparison.OrdinalIgnoreCase);
        var hasContext = user.Contains("\"hasContext\":true", StringComparison.OrdinalIgnoreCase);

        var correctness = large ? 5 : small ? 3 : 4;
        var helpfulness = large ? 5 : small ? 4 : 4;
        int? groundedness = hasContext ? (large ? 5 : 4) : null;
        var reasoning = large
            ? "clear, complete and well grounded in the supplied answer"
            : small
                ? "answers the question but omits detail"
                : "acceptable answer with minor gaps";

        return JsonSerializer.Serialize(new
        {
            correctness,
            helpfulness,
            groundedness,
            reasoning
        });
    }

    private async Task ApplyLatencyAsync(ProviderCall call, CancellationToken cancellationToken)
    {
        var delay = _options.DefaultLatencyMs;
        var raw = Lookup(call, "x-tg-mock-delay-ms");
        if (raw is not null && int.TryParse(raw, out var injected) && injected >= 0)
        {
            delay = injected;
        }

        if (delay > 0)
        {
            await Task.Delay(delay, cancellationToken);
        }
    }

    private static void ThrowIfInjected(ProviderCall call)
    {
        var raw = Lookup(call, "x-tg-mock-status");
        if (raw is null || !int.TryParse(raw, out var status) || status < 400)
        {
            return;
        }

        throw new Core.Errors.ProviderException(
            $"Mock provider injected error {status}.",
            status,
            status == 429 ? "rate_limit_exceeded" : "mock_error");
    }

    /// <summary>
    /// Reads a header, preferring the per-deployment variant. This lets a test fail only the
    /// first deployment in a fallback chain, e.g. <c>x-tg-mock-status-mock-small: 500</c>.
    /// </summary>
    private static string? Lookup(ProviderCall call, string header)
    {
        var deployment = call.Deployment.Deployment;
        if (!string.IsNullOrWhiteSpace(deployment) &&
            call.GatewayHeaders.TryGetValue($"{header}-{deployment.ToLowerInvariant()}", out var specific))
        {
            return specific;
        }

        return call.GatewayHeaders.TryGetValue(header, out var general) ? general : null;
    }
}
