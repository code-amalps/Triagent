using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Triagent.Application.Llm;
using Triagent.Infrastructure.Llm;

namespace Triagent.UnitTests;

internal static class LlmTestHelpers
{
    public const string ValidClassificationJson = """{"category":"order_status","priority":"normal","sentiment":"neutral","language":"en","confidence":0.9,"summary":"Where is my order?","needs_human_reason":null}""";
    public const string InvalidClassificationJson = """{"category":"not_a_category","priority":"normal","sentiment":"neutral","language":"en","confidence":0.9,"summary":"Bad category","needs_human_reason":null}""";
    public const string ValidPlanJson = """{"actions":[{"tool":"billing.issue_refund","args":{"order_id":"order-1","amount":149.99,"currency":"USD","reason_code":"damaged"},"rationale":"Refund requested."}],"escalate":false,"escalation_reason":null,"confidence":0.9}""";
    public const string ValidComposeJson = """{"reply_subject":"Re: Order","reply_body":"Hello from support.","internal_note":"Handled the request."}""";

    public static readonly Guid TenantId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    public static readonly Guid ExecutionId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    public static readonly Guid StepId = Guid.Parse("33333333-3333-4333-8333-333333333333");

    public static LlmRequest Request(
        LlmResponseSchema schema,
        string userContent = "Hello",
        string? systemPrompt = "You are a support agent.",
        string? model = null,
        string correlationId = "corr-1",
        int? stepSeq = 2,
        string? evalCase = "ticket-7",
        string purpose = LlmPurposes.Classify,
        string promptVersion = LlmPromptVersions.ClassifyV1)
    {
        return new LlmRequest(
            TenantId,
            ExecutionId,
            StepId,
            correlationId,
            stepSeq,
            purpose,
            promptVersion,
            evalCase,
            model,
            systemPrompt ?? string.Empty,
            [new LlmMessage("user", userContent)],
            0.1,
            300,
            schema);
    }

    public static LlmStructuredRequest StructuredRequest(
        LlmResponseSchema schema,
        string purpose,
        string promptVersion,
        string userContent,
        string? systemPrompt = "You are a support agent.",
        string? model = null,
        string correlationId = "corr-1",
        Guid? tenantId = null,
        Guid? executionId = null,
        int? stepSeq = 1)
    {
        return new LlmStructuredRequest(
            tenantId ?? TenantId,
            executionId ?? ExecutionId,
            StepId,
            correlationId,
            stepSeq,
            purpose,
            promptVersion,
            "ticket-7",
            model,
            systemPrompt ?? string.Empty,
            [new LlmMessage("user", userContent)],
            0.1,
            400,
            schema);
    }

    public static LlmStructuredRequest ClassificationRequest(string userContent = "Where is my order?") =>
        StructuredRequest(LlmOutputSchemas.Classification, LlmPurposes.Classify, LlmPromptVersions.ClassifyV1, userContent);

    public static LlmStructuredRequest PlanRequest(string userContent) =>
        StructuredRequest(LlmOutputSchemas.Plan, LlmPurposes.Plan, LlmPromptVersions.PlanV1, userContent);

    public static LlmStructuredRequest ComposeRequest(string userContent) =>
        StructuredRequest(LlmOutputSchemas.Compose, LlmPurposes.Compose, LlmPromptVersions.ComposeV1, userContent);

    public static StructuredLlmService CreateService(
        ILlmClient client,
        RecordingLlmCallRecorder recorder,
        LlmOptions options,
        CapturingLogger<StructuredLlmService>? logger = null) =>
        new(client, recorder, new LlmPriceTable(options), options, TimeProvider.System, logger ?? new CapturingLogger<StructuredLlmService>());

    public static LlmOptions PricedOptions(string model = "gpt-test", decimal inputPerMillion = 1m, decimal outputPerMillion = 2m) => new()
    {
        Provider = LlmProviders.ScriptedMock,
        StorePrompts = false,
        Pricing = new Dictionary<string, LlmModelPrice>(StringComparer.OrdinalIgnoreCase)
        {
            [model] = new LlmModelPrice { InputPerMillionUsd = inputPerMillion, OutputPerMillionUsd = outputPerMillion }
        }
    };

    public static string OpenAiResponse(string content, int promptTokens = 10, int completionTokens = 5, string model = "gpt-test") =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = "chatcmpl-test",
            ["model"] = model,
            ["choices"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["index"] = 0,
                    ["message"] = new Dictionary<string, object?> { ["role"] = "assistant", ["content"] = content }
                }
            },
            ["usage"] = new Dictionary<string, object?>
            {
                ["prompt_tokens"] = promptTokens,
                ["completion_tokens"] = completionTokens,
                ["total_tokens"] = promptTokens + completionTokens
            }
        });
}

internal sealed class RecordingLlmCallRecorder : ILlmCallRecorder
{
    public List<LlmCallRecord> Records { get; } = [];

    public Task RecordAsync(LlmCallRecord record, CancellationToken cancellationToken = default)
    {
        Records.Add(record);
        return Task.CompletedTask;
    }
}

internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Entries.Add((logLevel, formatter(state, exception)));
    }
}

internal sealed record RecordedRequest(
    HttpMethod Method,
    Uri Uri,
    IReadOnlyDictionary<string, string> Headers,
    string? ContentType,
    string? Body);

internal sealed class RecordingHttpHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, string?, CancellationToken, Task<HttpResponseMessage>>> _responders = new();

    public List<RecordedRequest> Requests { get; } = [];

    public RecordingHttpHandler Enqueue(Func<HttpRequestMessage, string?, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        _responders.Enqueue(responder);
        return this;
    }

    public RecordingHttpHandler EnqueueStatus(HttpStatusCode status, string body = "")
    {
        return Enqueue((_, _, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) }));
    }

    public RecordingHttpHandler EnqueueJson(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        return Enqueue((_, _, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
        }));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers) headers[header.Key] = string.Join(",", header.Value);
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, headers, request.Content?.Headers.ContentType?.MediaType, body));

        if (_responders.Count == 0) throw new InvalidOperationException("No HTTP responder is configured.");
        return await _responders.Dequeue()(request, body, cancellationToken);
    }
}
