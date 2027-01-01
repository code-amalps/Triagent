using System.Text.Json;
using Microsoft.Extensions.Logging;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;

namespace Triagent.Infrastructure.Llm;

public sealed class StructuredLlmService(
    ILlmClient client,
    ILlmCallRecorder recorder,
    LlmPriceTable priceTable,
    LlmOptions options,
    TimeProvider timeProvider,
    ILogger<StructuredLlmService> logger) : ILlmStructuredClient
{
    private static readonly JsonSerializerOptions DeserializeOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<LlmStructuredResult<T>> CompleteAsync<T>(LlmStructuredRequest request, CancellationToken cancellationToken = default)
        where T : class
    {
        ValidateRequest(request);
        var provider = client.Provider;
        var messages = request.Messages.ToList();
        var calls = new List<LlmCallSummary>();
        var maxAttempts = request.MaxAttempts ?? OrchestrationLimits.MaxStructuredAttempts;
        if (maxAttempts is < 1 or > OrchestrationLimits.MaxStructuredAttempts)
            throw new ArgumentOutOfRangeException(nameof(request), $"LLM MaxAttempts must be between 1 and {OrchestrationLimits.MaxStructuredAttempts}.");

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            var redactedPrompt = LlmPromptRedactor.BuildRedactedPrompt(request.SystemPrompt, messages);
            var promptHash = LlmPromptRedactor.Hash(redactedPrompt);
            var llmRequest = new LlmRequest(
                request.TenantId,
                request.ExecutionId,
                request.StepId,
                request.CorrelationId,
                request.StepSeq,
                request.Purpose,
                request.PromptVersion,
                request.EvalCase,
                request.Model,
                request.SystemPrompt,
                messages.ToArray(),
                request.Temperature,
                request.MaxTokens,
                request.ResponseSchema);

            var started = timeProvider.GetTimestamp();
            LlmCompletion completion;
            try
            {
                completion = await client.CompleteAsync(llmRequest, cancellationToken);
            }
            catch (LlmProviderException exception)
            {
                var elapsedMs = ElapsedMilliseconds(started);
                var errorModel = ResolveModel(request, null);
                var errorRecord = await RecordAsync(
                    request, provider, errorModel, LlmCallStatuses.Error, 0, 0,
                    priceTable.Price(errorModel, 0, 0), elapsedMs, promptHash, redactedPrompt, null, cancellationToken);
                calls.Add(ToSummary(errorRecord));
                return new LlmStructuredResult<T>(false, default, exception.ErrorCode, exception.Message, provider, errorModel, calls);
            }

            var attemptProvider = completion.Provider ?? provider;
            var model = ResolveModel(request, completion.Model);
            var promptTokens = Math.Max(0, completion.PromptTokens);
            var completionTokens = Math.Max(0, completion.CompletionTokens);
            var pricing = ResolvePrice(request, model, promptTokens, completionTokens);
            if (!pricing.PricingConfigured)
                logger.LogWarning(
                    "LLM pricing not configured for provider {Provider} model {Model}; recording cost 0 (pricing not configured).",
                    attemptProvider, model);

            var (value, validationErrors) = ValidateAndDeserialize<T>(completion.Content, request.ResponseSchema);
            if (validationErrors.Count == 0 && value is not null)
            {
                var okRecord = await RecordAsync(
                    request, attemptProvider, model, LlmCallStatuses.Ok, promptTokens, completionTokens,
                    pricing, Math.Max(0, completion.LatencyMs), promptHash, redactedPrompt, completion.Content, cancellationToken);
                calls.Add(ToSummary(okRecord));
                return new LlmStructuredResult<T>(true, value, null, null, attemptProvider, model, calls);
            }

            var errorSummary = validationErrors.Count > 0
                ? string.Join("; ", validationErrors)
                : "Output did not match the expected contract.";
            var invalidRecord = await RecordAsync(
                request, attemptProvider, model, LlmCallStatuses.InvalidOutput, promptTokens, completionTokens,
                pricing, Math.Max(0, completion.LatencyMs), promptHash, redactedPrompt, completion.Content, cancellationToken);
            calls.Add(ToSummary(invalidRecord));

            if (attempt < maxAttempts - 1)
            {
                if (!string.IsNullOrEmpty(completion.Content))
                    messages.Add(new LlmMessage("assistant", completion.Content));
                messages.Add(new LlmMessage(
                    "user",
                    $"Your previous response was invalid. Validation errors: {errorSummary}. Reply with only a corrected JSON object that satisfies the required schema."));
                continue;
            }

            return new LlmStructuredResult<T>(false, default, LlmFailureCodes.InvalidOutput, errorSummary, attemptProvider, model, calls);
        }

        throw new InvalidOperationException("The structured LLM retry loop terminated unexpectedly.");
    }

    private async Task<LlmCallRecord> RecordAsync(
        LlmStructuredRequest request,
        string provider,
        string model,
        string status,
        int promptTokens,
        int completionTokens,
        LlmPriceResult pricing,
        int latencyMs,
        string promptHash,
        string redactedPrompt,
        string? rawResponse,
        CancellationToken cancellationToken)
    {
        var record = new LlmCallRecord(
            Guid.CreateVersion7(),
            request.TenantId,
            request.ExecutionId,
            request.StepId,
            request.Purpose,
            provider,
            model,
            request.PromptVersion,
            promptTokens,
            completionTokens,
            pricing.CostUsd,
            latencyMs,
            status,
            promptHash,
            options.StorePrompts ? redactedPrompt : null,
            options.StorePrompts && rawResponse is not null ? LlmPromptRedactor.Redact(rawResponse) : null,
            pricing.PricingConfigured,
            timeProvider.GetUtcNow());
        await recorder.RecordAsync(record, cancellationToken);
        return record;
    }

    private LlmPriceResult ResolvePrice(LlmStructuredRequest request, string model, int promptTokens, int completionTokens)
    {
        var priced = priceTable.Price(model, promptTokens, completionTokens);
        if (priced.PricingConfigured) return priced;
        foreach (var candidate in new[] { request.Model, options.Model, options.Deployment })
        {
            if (string.IsNullOrWhiteSpace(candidate) || string.Equals(candidate, model, StringComparison.OrdinalIgnoreCase)) continue;
            priced = priceTable.Price(candidate, promptTokens, completionTokens);
            if (priced.PricingConfigured) return priced;
        }
        return priced;
    }

    private string ResolveModel(LlmStructuredRequest request, string? completionModel)
    {
        if (!string.IsNullOrWhiteSpace(completionModel)) return completionModel;
        if (!string.IsNullOrWhiteSpace(request.Model)) return request.Model;
        if (!string.IsNullOrWhiteSpace(options.Model)) return options.Model;
        if (!string.IsNullOrWhiteSpace(options.Deployment)) return options.Deployment;
        return string.Empty;
    }

    private int ElapsedMilliseconds(long startedTimestamp) =>
        (int)Math.Min(int.MaxValue, Math.Max(0, timeProvider.GetElapsedTime(startedTimestamp).TotalMilliseconds));

    private static (T? Value, List<string> Errors) ValidateAndDeserialize<T>(string content, LlmResponseSchema schema) where T : class
    {
        var errors = LlmJsonSchemaValidator.Validate(content, schema.JsonSchema).ToList();
        if (errors.Count > 0) return (null, errors);
        try
        {
            var value = JsonSerializer.Deserialize<T>(content, DeserializeOptions);
            if (value is null)
            {
                errors.Add("Output deserialized to null.");
                return (null, errors);
            }
            return (value, errors);
        }
        catch (JsonException)
        {
            errors.Add("Output could not be deserialized to the expected contract.");
            return (null, errors);
        }
    }

    private static LlmCallSummary ToSummary(LlmCallRecord record) => new(
        record.Id,
        record.Status,
        record.PromptTokens,
        record.CompletionTokens,
        record.CostUsd,
        record.LatencyMs,
        record.PricingConfigured);

    private static void ValidateRequest(LlmStructuredRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.TenantId == Guid.Empty) throw new ArgumentException("A tenant id is required for LLM calls.", nameof(request));
        if (request.ExecutionId == Guid.Empty) throw new ArgumentException("An execution id is required for LLM calls.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.CorrelationId)) throw new ArgumentException("A correlation id is required for LLM calls.", nameof(request));
        if (!LlmPurposes.All.Contains(request.Purpose)) throw new ArgumentException($"Unsupported LLM purpose '{request.Purpose}'.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.PromptVersion)) throw new ArgumentException("A prompt version is required for LLM calls.", nameof(request));
        if (double.IsNaN(request.Temperature) || double.IsInfinity(request.Temperature) || request.Temperature is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(request), "LLM temperature must be between 0 and 2.");
        if (request.MaxTokens <= 0) throw new ArgumentOutOfRangeException(nameof(request), "LLM max tokens must be positive.");
        if (request.Messages.Count == 0) throw new ArgumentException("At least one LLM message is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.ResponseSchema.Name) || string.IsNullOrWhiteSpace(request.ResponseSchema.JsonSchema))
            throw new ArgumentException("An LLM response schema is required.", nameof(request));
    }
}
