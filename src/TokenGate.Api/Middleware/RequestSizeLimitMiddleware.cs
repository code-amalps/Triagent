using Microsoft.Extensions.Options;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;

namespace TokenGate.Api.Middleware;

/// <summary>
/// Rejects oversized gateway requests before their bodies are read. Kestrel enforces the same
/// ceiling for chunked requests without a <c>Content-Length</c>; this middleware makes the
/// failure an OpenAI-format 413 in the test host and in front of the model pipeline.
/// </summary>
public sealed class RequestSizeLimitMiddleware
{
    private readonly RequestDelegate _next;
    private readonly LimitOptions _options;

    public RequestSizeLimitMiddleware(RequestDelegate next, IOptions<LimitOptions> options)
    {
        _next = next;
        _options = options.Value;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var limit = _options.MaxRequestBodyBytes;
        if (limit > 0 &&
            context.Request.Path.StartsWithSegments("/v1") &&
            context.Request.ContentLength is { } length &&
            length > limit)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(
                OpenAiErrorEnvelope.Create(
                    $"The request body exceeds the {limit} byte limit.",
                    "invalid_request_error",
                    "request_too_large"),
                JsonDefaults.Api);
            return;
        }

        await _next(context);
    }
}
