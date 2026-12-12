using System.Text.Json;
using Microsoft.Extensions.Options;
using TokenGate.Core;
using TokenGate.Core.Models;
using TokenGate.Core.Providers;
using TokenGate.Core.Tokens;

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

        var toolCalls = BuildToolCalls(call);
        var answer = toolCalls is null ? BuildAnswer(call) : string.Empty;
        var promptTokens = TokenEstimator.EstimatePrompt(call.Request, _options.TokenPerWord);
        var completionTokens = toolCalls is null
            ? TokenEstimator.Estimate(answer, _options.TokenPerWord)
            : TokenEstimator.Estimate(
                string.Join(' ', toolCalls.Select(callElement => callElement.GetRawText())),
                _options.TokenPerWord);
        var count = ToolCount(call.Request.N);
        var logprobs = call.Request.Logprobs == true ? BuildLogprobs(answer) : null;

        var choices = new List<ChatChoice>(count);
        for (var index = 0; index < count; index++)
        {
            choices.Add(new ChatChoice
            {
                Index = index,
                Message = toolCalls is null
                    ? ChatMessage.Text("assistant", answer)
                    : new ChatMessage { Role = "assistant", ToolCalls = toolCalls },
                FinishReason = toolCalls is null ? "stop" : "tool_calls",
                Logprobs = logprobs
            });
        }

        return new ChatCompletionResponse
        {
            Id = "chatcmpl-" + Ulid.NewUlid(),
            Created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Model = call.Deployment.Model ?? call.Request.Model,
            Choices = choices,
            Usage = BuildUsage(promptTokens, completionTokens * count),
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

        var toolCalls = BuildToolCalls(call);
        var answer = toolCalls is null ? BuildAnswer(call) : string.Empty;
        var id = "chatcmpl-" + Ulid.NewUlid();
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var model = call.Deployment.Model ?? call.Request.Model;
        var count = ToolCount(call.Request.N);

        foreach (var index in Enumerable.Range(0, count))
        {
            yield return new ChatCompletionChunk
            {
                Id = id,
                Created = created,
                Model = model,
                Choices = [new ChunkChoice { Index = index, Delta = new ChatDelta { Role = "assistant" } }]
            };
        }

        if (toolCalls is null)
        {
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
                    Choices = Enumerable.Range(0, count)
                        .Select(index => new ChunkChoice
                        {
                            Index = index,
                            Delta = new ChatDelta { Content = content },
                            Logprobs = call.Request.Logprobs == true ? BuildLogprobs(content) : null
                        })
                        .ToList()
                };
            }
        }
        else
        {
            yield return new ChatCompletionChunk
            {
                Id = id,
                Created = created,
                Model = model,
                Choices = Enumerable.Range(0, count)
                    .Select(index => new ChunkChoice
                    {
                        Index = index,
                        Delta = new ChatDelta { ToolCalls = toolCalls }
                    })
                    .ToList()
            };
        }

        var promptTokens = TokenEstimator.EstimatePrompt(call.Request, _options.TokenPerWord);
        var completionTokens = toolCalls is null
            ? TokenEstimator.Estimate(answer, _options.TokenPerWord)
            : TokenEstimator.Estimate(
                string.Join(' ', toolCalls.Select(callElement => callElement.GetRawText())),
                _options.TokenPerWord);
        var includeUsage = call.Request.StreamOptions?.IncludeUsage == true;

        yield return new ChatCompletionChunk
        {
            Id = id,
            Created = created,
            Model = model,
            Choices = Enumerable.Range(0, count)
                .Select(index => new ChunkChoice
                {
                    Index = index,
                    Delta = new ChatDelta(),
                    FinishReason = toolCalls is null ? "stop" : "tool_calls"
                })
                .ToList(),
            Usage = includeUsage ? BuildUsage(promptTokens, completionTokens * count) : null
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
        string answer;
        if (call.GatewayHeaders.TryGetValue("x-tg-mock-answer", out var custom) && !string.IsNullOrWhiteSpace(custom))
        {
            answer = custom;
        }
        else if (TryBuildJudgeAnswer(call) is { } judgeAnswer)
        {
            answer = judgeAnswer;
        }
        else
        {
            var prompt = call.Request.GetLastUserText().Trim();
            answer = prompt.Length == 0
                ? $"Mock response from {call.Deployment.Model ?? call.Deployment.Deployment ?? "mock"}."
                : $"Mock answer from {call.Deployment.Model ?? call.Deployment.Deployment ?? "mock"}: {Truncate(prompt, 160)}";
        }

        answer = ApplyStop(answer, call.Request.Stop);
        if (IsJsonMode(call.Request.ResponseFormat))
        {
            answer = JsonSerializer.Serialize(new { answer }, JsonDefaults.Api);
        }

        return answer;
    }

    /// <summary>
    /// Deterministic tool-call output. The mock returns a tool call whenever tools are present
    /// and <c>tool_choice</c> is not <c>none</c>; <c>required</c> with several tools returns two
    /// parallel calls so clients can exercise that shape without a real model.
    /// </summary>
    private static List<JsonElement>? BuildToolCalls(ProviderCall call)
    {
        var tools = call.Request.Tools;
        if (tools is not { Count: > 0 })
        {
            return null;
        }

        if (call.Request.ToolChoice is { } choice &&
            choice.ValueKind == JsonValueKind.String &&
            string.Equals(choice.GetString(), "none", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var names = tools
            .Select(ToolName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (names.Count == 0)
        {
            return null;
        }

        var requested = RequestedToolName(call.Request.ToolChoice);
        if (requested is not null)
        {
            names = [requested];
        }
        else if (call.Request.ToolChoice is { ValueKind: JsonValueKind.String } requiredChoice &&
                 string.Equals(requiredChoice.GetString(), "required", StringComparison.OrdinalIgnoreCase))
        {
            names = names.Take(2).ToList();
        }
        else
        {
            names = names.Take(1).ToList();
        }

        var query = Truncate(call.Request.GetLastUserText().Trim(), 80);
        var arguments = JsonSerializer.Serialize(new { query }, JsonDefaults.Api);
        return names
            .Select(name => JsonSerializer.SerializeToElement(new
            {
                id = "call_" + Ulid.NewUlid(),
                type = "function",
                function = new { name, arguments }
            }, JsonDefaults.Api))
            .ToList();
    }

    private static string? ToolName(JsonElement tool)
    {
        if (tool.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (tool.TryGetProperty("function", out var function) &&
            function.ValueKind == JsonValueKind.Object &&
            function.TryGetProperty("name", out var functionName) &&
            functionName.ValueKind == JsonValueKind.String)
        {
            return functionName.GetString();
        }

        return tool.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString()
            : null;
    }

    private static string? RequestedToolName(JsonElement? toolChoice)
    {
        if (toolChoice is not { ValueKind: JsonValueKind.Object } choice)
        {
            return null;
        }

        if (choice.TryGetProperty("function", out var function) &&
            function.ValueKind == JsonValueKind.Object &&
            function.TryGetProperty("name", out var name) &&
            name.ValueKind == JsonValueKind.String)
        {
            return name.GetString();
        }

        return null;
    }

    private static bool IsJsonMode(JsonElement? responseFormat)
    {
        if (responseFormat is not { ValueKind: JsonValueKind.Object } format ||
            !format.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var value = type.GetString();
        return string.Equals(value, "json_object", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(value, "json_schema", StringComparison.OrdinalIgnoreCase);
    }

    private static string ApplyStop(string answer, JsonElement? stop)
    {
        if (stop is not { } value)
        {
            return answer;
        }

        var candidates = new List<string>();
        if (value.ValueKind == JsonValueKind.String)
        {
            candidates.Add(value.GetString() ?? string.Empty);
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            candidates.AddRange(value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString() ?? string.Empty));
        }

        var cut = candidates
            .Where(candidate => candidate.Length > 0)
            .Select(candidate => answer.IndexOf(candidate, StringComparison.Ordinal))
            .Where(index => index >= 0)
            .DefaultIfEmpty(-1)
            .Min();
        return cut >= 0 ? answer[..cut] : answer;
    }

    private static int ToolCount(int? requested) =>
        Math.Clamp(requested ?? 1, 1, 8);

    private static JsonElement? BuildLogprobs(string answer)
    {
        if (string.IsNullOrEmpty(answer))
        {
            return null;
        }

        var tokens = answer.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var content = tokens.Select((token, index) => new
        {
            token,
            logprob = -0.01d * (index + 1),
            bytes = Array.Empty<int>(),
            top_logprobs = Array.Empty<object>()
        }).ToList();

        return JsonSerializer.SerializeToElement(new { content, refusal = (object?)null }, JsonDefaults.Api);
    }

    private static string Truncate(string value, int max)
    {
        if (value.Length <= max)
        {
            return value;
        }

        return value[..max] + "...";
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
