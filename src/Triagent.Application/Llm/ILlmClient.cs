namespace Triagent.Application.Llm;

public sealed record LlmMessage(string Role, string Content);

public sealed record LlmResponseSchema(string Name, string JsonSchema);

public sealed record LlmRequest(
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
    LlmResponseSchema ResponseSchema);

public sealed record LlmCompletion(
    string Model,
    string Content,
    int PromptTokens,
    int CompletionTokens,
    int LatencyMs,
    string? Provider = null);

public interface ILlmClient
{
    string Provider { get; }

    Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default);
}

public static class LlmProviders
{
    public const string HeuristicMock = "HeuristicMock";
    public const string ScriptedMock = "ScriptedMock";
    public const string OpenAiCompatible = "OpenAiCompatible";
    public const string AzureOpenAi = "AzureOpenAi";
}

public static class LlmPurposes
{
    public const string Classify = "classify";
    public const string Plan = "plan";
    public const string Compose = "compose";
    public const string Eval = "eval";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Classify, Plan, Compose, Eval
    };
}

public static class LlmPromptVersions
{
    public const string ClassifyV1 = "classify.v1";
    public const string PlanV1 = "plan.v1";
    public const string ComposeV1 = "compose.v1";
}

public static class LlmCallStatuses
{
    public const string Ok = "Ok";
    public const string InvalidOutput = "InvalidOutput";
    public const string Error = "Error";
}

public static class LlmFailureCodes
{
    public const string InvalidOutput = "invalid_output";
    public const string ProviderUnavailable = "provider_unavailable";
    public const string ProviderTimeout = "provider_timeout";
    public const string ProviderError = "provider_error";
    public const string ProviderInvalidResponse = "invalid_provider_response";
}

public sealed class LlmProviderException(string errorCode, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string ErrorCode { get; } = errorCode;
}
