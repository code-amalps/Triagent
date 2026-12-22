using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Triagent.Application.Llm;

namespace Triagent.Infrastructure.Llm;

public abstract class OpenAiChatClientBase : ILlmClient
{
    private readonly HttpClient _httpClient;

    protected OpenAiChatClientBase(HttpClient httpClient, LlmOptions options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _httpClient = httpClient;
        Options = options;
        TimeProvider = timeProvider;
    }

    protected LlmOptions Options { get; }
    protected TimeProvider TimeProvider { get; }

    public abstract string Provider { get; }

    protected abstract Uri BuildEndpoint();
    protected abstract Task ApplyAuthenticationAsync(HttpRequestMessage message, CancellationToken cancellationToken);

    protected virtual string RequestedModel(LlmRequest request) =>
        !string.IsNullOrWhiteSpace(request.Model) ? request.Model : (Options.Model ?? string.Empty);

    public async Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = RequestedModel(request);
        if (string.IsNullOrWhiteSpace(model))
            throw new LlmProviderException(LlmFailureCodes.ProviderError, $"No model is configured for LLM provider '{Provider}'.");

        var endpoint = BuildEndpoint();
        var useJsonSchema = Options.UseJsonSchema;
        var schemaFallbackUsed = false;
        var retries = 0;

        while (true)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Options.Timeout);
            using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = CreateRequestBody(request, model, useJsonSchema)
            };
            await ApplyAuthenticationAsync(message, cancellationToken);
            ApplyHeaders(message, request);

            var started = TimeProvider.GetTimestamp();
            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (retries < Options.MaxRetries)
                {
                    retries++;
                    await DelayBeforeRetryAsync(retries, cancellationToken);
                    continue;
                }
                throw new LlmProviderException(LlmFailureCodes.ProviderTimeout, $"LLM provider '{Provider}' timed out.");
            }
            catch (HttpRequestException exception)
            {
                if (retries < Options.MaxRetries)
                {
                    retries++;
                    await DelayBeforeRetryAsync(retries, cancellationToken);
                    continue;
                }
                throw new LlmProviderException(LlmFailureCodes.ProviderUnavailable, $"LLM provider '{Provider}' is unavailable.", exception);
            }

            using (response)
            {
                string body;
                try
                {
                    body = await response.Content.ReadAsStringAsync(timeout.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    if (retries < Options.MaxRetries)
                    {
                        retries++;
                        await DelayBeforeRetryAsync(retries, cancellationToken);
                        continue;
                    }
                    throw new LlmProviderException(LlmFailureCodes.ProviderTimeout, $"LLM provider '{Provider}' timed out while reading the response.");
                }

                if (Options.UseJsonSchema && !schemaFallbackUsed && response.StatusCode == HttpStatusCode.BadRequest && LooksLikeUnsupportedResponseFormat(body))
                {
                    schemaFallbackUsed = true;
                    useJsonSchema = false;
                    continue;
                }

                if (IsTransient(response.StatusCode))
                {
                    if (retries < Options.MaxRetries)
                    {
                        retries++;
                        await DelayBeforeRetryAsync(retries, cancellationToken);
                        continue;
                    }
                    throw new LlmProviderException(LlmFailureCodes.ProviderUnavailable, $"LLM provider '{Provider}' returned HTTP {(int)response.StatusCode} after retries.");
                }

                if (!response.IsSuccessStatusCode)
                    throw new LlmProviderException(LlmFailureCodes.ProviderError, $"LLM provider '{Provider}' returned HTTP {(int)response.StatusCode}.");

                var latencyMs = (int)Math.Min(int.MaxValue, Math.Max(0, TimeProvider.GetElapsedTime(started).TotalMilliseconds));
                return ParseResponse(body, model, latencyMs);
            }
        }
    }

    private async Task DelayBeforeRetryAsync(int retryNumber, CancellationToken cancellationToken)
    {
        if (Options.RetryBaseDelayMs <= 0) return;
        var delayMs = Math.Min(5_000, Options.RetryBaseDelayMs * (1 << Math.Min(retryNumber - 1, 5)));
        await Task.Delay(TimeSpan.FromMilliseconds(delayMs), TimeProvider, cancellationToken);
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;

    private static bool LooksLikeUnsupportedResponseFormat(string body) =>
        body.Contains("response_format", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("json_schema", StringComparison.OrdinalIgnoreCase);

    private static StringContent CreateRequestBody(LlmRequest request, string model, bool useJsonSchema)
    {
        var messages = new JsonArray();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
            messages.Add(new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt });
        foreach (var message in request.Messages)
            messages.Add(new JsonObject { ["role"] = message.Role, ["content"] = message.Content });

        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = messages,
            ["temperature"] = request.Temperature,
            ["max_tokens"] = request.MaxTokens
        };

        if (useJsonSchema)
        {
            using var schemaDocument = JsonDocument.Parse(request.ResponseSchema.JsonSchema);
            var schemaNode = JsonNode.Parse(schemaDocument.RootElement.GetRawText())
                ?? throw new InvalidOperationException("The structured response schema cannot be null.");
            body["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject
                {
                    ["name"] = request.ResponseSchema.Name,
                    ["strict"] = true,
                    ["schema"] = schemaNode
                }
            };
        }
        else
        {
            body["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        return new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
    }

    private static void ApplyHeaders(HttpRequestMessage message, LlmRequest request)
    {
        message.Headers.TryAddWithoutValidation("X-Correlation-Id", request.CorrelationId);
        message.Headers.TryAddWithoutValidation("X-Triagent-Tenant", request.TenantId.ToString());
        message.Headers.TryAddWithoutValidation("X-Triagent-Execution-Id", request.ExecutionId.ToString());
        if (request.StepSeq.HasValue)
            message.Headers.TryAddWithoutValidation("X-Triagent-Step", request.StepSeq.Value.ToString(CultureInfo.InvariantCulture));
        message.Headers.TryAddWithoutValidation("X-Triagent-Purpose", request.Purpose);
        message.Headers.TryAddWithoutValidation("X-Triagent-Prompt-Version", request.PromptVersion);
        if (!string.IsNullOrWhiteSpace(request.EvalCase))
            message.Headers.TryAddWithoutValidation("X-Triagent-Eval-Case", request.EvalCase);
    }

    private LlmCompletion ParseResponse(string body, string requestedModel, int latencyMs)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException exception)
        {
            throw new LlmProviderException(LlmFailureCodes.ProviderInvalidResponse, $"LLM provider '{Provider}' returned a non-JSON response.", exception);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                throw new LlmProviderException(LlmFailureCodes.ProviderInvalidResponse, $"LLM provider '{Provider}' returned no choices.");
            }

            var first = choices[0];
            if (first.ValueKind != JsonValueKind.Object ||
                !first.TryGetProperty("message", out var message) ||
                message.ValueKind != JsonValueKind.Object ||
                !message.TryGetProperty("content", out var contentElement) ||
                contentElement.ValueKind != JsonValueKind.String)
            {
                throw new LlmProviderException(LlmFailureCodes.ProviderInvalidResponse, $"LLM provider '{Provider}' returned no message content.");
            }

            var content = contentElement.GetString();
            if (content is null)
                throw new LlmProviderException(LlmFailureCodes.ProviderInvalidResponse, $"LLM provider '{Provider}' returned null message content.");

            if (!root.TryGetProperty("usage", out var usage) ||
                usage.ValueKind != JsonValueKind.Object ||
                !TryReadTokenCount(usage, "prompt_tokens", out var promptTokens) ||
                !TryReadTokenCount(usage, "completion_tokens", out var completionTokens))
            {
                throw new LlmProviderException(LlmFailureCodes.ProviderInvalidResponse, $"LLM provider '{Provider}' returned no valid token usage.");
            }

            var responseModel = root.TryGetProperty("model", out var modelElement) &&
                modelElement.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(modelElement.GetString())
                    ? modelElement.GetString()!
                    : requestedModel;

            return new LlmCompletion(responseModel, content, promptTokens, completionTokens, latencyMs);
        }
    }

    private static bool TryReadTokenCount(JsonElement usage, string propertyName, out int value)
    {
        value = 0;
        return usage.TryGetProperty(propertyName, out var tokenElement) &&
            tokenElement.ValueKind == JsonValueKind.Number &&
            tokenElement.TryGetInt32(out value) &&
            value >= 0;
    }
}
