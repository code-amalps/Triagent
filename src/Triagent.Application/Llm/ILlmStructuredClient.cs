namespace Triagent.Application.Llm;

public sealed record LlmStructuredRequest(
    Guid TenantId,
    Guid ExecutionId,
    Guid? StepId,
    string CorrelationId,
    int? StepSeq,
    string Purpose,
    string PromptVersion,
    string? EvalCase,
    string? Model,
    string SystemPrompt,
    IReadOnlyList<LlmMessage> Messages,
    double Temperature,
    int MaxTokens,
    LlmResponseSchema ResponseSchema,
    int? MaxAttempts = null);

public sealed record LlmCallRecord(
    Guid Id,
    Guid TenantId,
    Guid ExecutionId,
    Guid? StepId,
    string Purpose,
    string Provider,
    string Model,
    string PromptVersion,
    int PromptTokens,
    int CompletionTokens,
    decimal CostUsd,
    int LatencyMs,
    string Status,
    string PromptRedactedHash,
    string? PromptText,
    string? ResponseText,
    bool PricingConfigured,
    DateTimeOffset CreatedAt);

public sealed record LlmCallSummary(
    Guid Id,
    string Status,
    int PromptTokens,
    int CompletionTokens,
    decimal CostUsd,
    int LatencyMs,
    bool PricingConfigured);

public sealed record LlmStructuredResult<T>(
    bool Success,
    T? Value,
    string? FailureCode,
    string? Error,
    string Provider,
    string Model,
    IReadOnlyList<LlmCallSummary> Calls)
    where T : class;

public interface ILlmCallRecorder
{
    Task RecordAsync(LlmCallRecord record, CancellationToken cancellationToken = default);
}

public interface ILlmStructuredClient
{
    Task<LlmStructuredResult<T>> CompleteAsync<T>(LlmStructuredRequest request, CancellationToken cancellationToken = default)
        where T : class;
}
