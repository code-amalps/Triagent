using System.Text.Json;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;

namespace TokenGate.Api.Middleware;

/// <summary>Converts gateway and provider exceptions into the OpenAI error envelope.</summary>
public sealed class GatewayExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GatewayExceptionMiddleware> _logger;

    public GatewayExceptionMiddleware(RequestDelegate next, ILogger<GatewayExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (GatewayException ex)
        {
            await WriteAsync(context, ex.StatusCode, ex.ToEnvelope());
        }
        catch (ProviderException ex)
        {
            _logger.LogWarning("Provider failure: status {Status}, code {Code}.", ex.StatusCode, ex.Code);
            var envelope = OpenAiErrorEnvelope.Create(
                ex.Message,
                ex.StatusCode == 429 ? "rate_limit_error" : "server_error",
                ex.Code ?? "provider_error");
            await WriteAsync(context, ex.StatusCode, envelope);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Malformed JSON request body.");
            var envelope = OpenAiErrorEnvelope.Create("The request body is not valid JSON.", "invalid_request_error", "invalid_json");
            await WriteAsync(context, 400, envelope);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            _logger.LogWarning("Rejected an oversized request body.");
            var envelope = OpenAiErrorEnvelope.Create(
                "The request body is too large.",
                "invalid_request_error",
                "request_too_large");
            await WriteAsync(context, StatusCodes.Status413PayloadTooLarge, envelope);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Client disconnected; nothing to write.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled gateway error.");
            var envelope = OpenAiErrorEnvelope.Create("An internal error occurred.", "server_error", "internal_error");
            await WriteAsync(context, 500, envelope);
        }
    }

    private static async Task WriteAsync(HttpContext context, int statusCode, OpenAiErrorEnvelope envelope)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(envelope, JsonDefaults.Api);
    }
}
