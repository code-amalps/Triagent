using System.Collections.Concurrent;
using Triagent.Application.Llm;

namespace Triagent.Infrastructure.Llm;

public sealed record ScriptedLlmResponse(
    string? Content,
    int PromptTokens = 0,
    int CompletionTokens = 0,
    string? Model = null,
    string? ErrorCode = null,
    string? ErrorMessage = null)
{
    public static ScriptedLlmResponse Json(string content, int promptTokens = 0, int completionTokens = 0, string? model = null) =>
        new(content, promptTokens, completionTokens, model);

    public static ScriptedLlmResponse Failure(string errorCode, string message) =>
        new(null, ErrorCode: errorCode, ErrorMessage: message);
}

/// <summary>Tests-only provider that replays pre-scripted outputs, including invalid or failing ones.</summary>
public sealed class ScriptedMockLlmClient : ILlmClient
{
    private readonly ConcurrentQueue<ScriptedLlmResponse> _responses = new();
    private readonly ConcurrentQueue<LlmRequest> _requests = new();

    public string Provider => LlmProviders.ScriptedMock;
    public int Remaining => _responses.Count;
    public IReadOnlyList<LlmRequest> Requests => _requests.ToArray();

    public void Clear() { while (_responses.TryDequeue(out _)) { } }
    public void Enqueue(ScriptedLlmResponse response) => _responses.Enqueue(response);
    public void Enqueue(string content, int promptTokens = 0, int completionTokens = 0, string? model = null) =>
        _responses.Enqueue(ScriptedLlmResponse.Json(content, promptTokens, completionTokens, model));
    public void EnqueueFailure(string errorCode, string message) =>
        _responses.Enqueue(ScriptedLlmResponse.Failure(errorCode, message));

    public Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        _requests.Enqueue(request);
        if (!_responses.TryDequeue(out var response))
            throw new LlmProviderException(LlmFailureCodes.ProviderError, "ScriptedMock has no scripted response remaining.");
        if (!string.IsNullOrWhiteSpace(response.ErrorCode))
            throw new LlmProviderException(response.ErrorCode, response.ErrorMessage ?? "Scripted provider failure.");

        return Task.FromResult(new LlmCompletion(
            response.Model ?? "scripted-mock",
            response.Content ?? string.Empty,
            response.PromptTokens,
            response.CompletionTokens,
            0));
    }
}
