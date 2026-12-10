using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Core.Configuration;
using TokenGate.Core.Metering;
using TokenGate.Core.Models;
using TokenGate.Evaluation.Redaction;

namespace TokenGate.Api.Logging;

/// <summary>
/// Captures a redacted copy of a prompt and response when the key has logging enabled and
/// the global sampler selects the request. Failures are swallowed: payload logging is
/// telemetry and must never affect the gateway response.
/// </summary>
public sealed class PayloadLogger
{
    private readonly IRedactor _redactor;
    private readonly IOptions<PayloadLoggingOptions> _options;
    private readonly IRequestPayloadWriter _writer;

    public PayloadLogger(
        IRedactor redactor,
        IOptions<PayloadLoggingOptions> options,
        IRequestPayloadWriter writer)
    {
        _redactor = redactor;
        _options = options;
        _writer = writer;
    }

    public void Capture(
        GatewayPrincipal principal,
        string requestId,
        ChatRequest request,
        string? responseText)
    {
        try
        {
            var options = _options.Value;
            if (!options.Enabled || !principal.AllowLogging)
            {
                return;
            }

            var rate = Math.Clamp(options.SampleRate, 0, 1);
            if (rate <= 0 || (rate < 1 && Random.Shared.NextDouble() >= rate))
            {
                return;
            }

            var prompt = BuildPrompt(request);
            if (prompt.Length > options.MaxPromptChars)
            {
                prompt = prompt[..Math.Max(0, options.MaxPromptChars)];
            }

            if (responseText is { Length: > 0 } && responseText.Length > options.MaxResponseChars)
            {
                responseText = responseText[..Math.Max(0, options.MaxResponseChars)];
            }

            var promptResult = _redactor.Redact(prompt);
            var responseResult = _redactor.Redact(responseText);
            var now = DateTimeOffset.UtcNow;
            var retentionDays = Math.Max(1, options.RetentionDays);

            _writer.TryEnqueue(new RequestPayloadRecord
            {
                RequestId = requestId,
                TenantId = principal.TenantId,
                PromptRedacted = promptResult.Text,
                ResponseRedacted = string.IsNullOrEmpty(responseResult.Text) ? null : responseResult.Text,
                RedactionCount = promptResult.Count + responseResult.Count,
                ExpiresAt = now.AddDays(retentionDays),
                CreatedAt = now
            });
        }
        catch
        {
            // Never let payload capture break a completion.
        }
    }

    private static string BuildPrompt(ChatRequest request)
    {
        var builder = new StringBuilder();
        foreach (var message in request.Messages)
        {
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(message.Role).Append(": ").Append(message.GetText());
            if (message.ToolCalls is { Count: > 0 })
            {
                builder.Append(" [tool_calls: ")
                    .Append(JsonSerializer.Serialize(message.ToolCalls, JsonDefaults.Api))
                    .Append(']');
            }
        }

        return builder.ToString();
    }
}
