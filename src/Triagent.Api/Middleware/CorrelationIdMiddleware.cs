using System.Diagnostics;
using System.Diagnostics.Metrics;
using Triagent.Infrastructure.Telemetry;

namespace Triagent.Api.Middleware;

public sealed class CorrelationIdMiddleware(
    RequestDelegate next,
    ILogger<CorrelationIdMiddleware> logger,
    TriagentTelemetry telemetry)
{
    private const string HeaderName = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = GetCorrelationId(context.Request.Headers[HeaderName].ToString());
        context.Response.Headers[HeaderName] = correlationId;

        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = correlationId
        });
        using var activity = telemetry.Activities.StartActivity("http.request", ActivityKind.Server);
        activity?.SetTag("correlation.id", correlationId);
        activity?.SetTag("http.request.method", context.Request.Method);

        try
        {
            await next(context);
        }
        finally
        {
            var tags = new TagList
            {
                { "http.request.method", context.Request.Method },
                { "http.response.status_code", context.Response.StatusCode }
            };
            telemetry.HttpRequests.Add(1, tags);
            logger.LogInformation("HTTP request completed with status {StatusCode}", context.Response.StatusCode);
        }
    }

    public static string GetCorrelationId(string candidate)
    {
        if (candidate.Length is > 0 and <= 128 && candidate.All(IsAllowedCharacter))
        {
            return candidate;
        }

        return Guid.CreateVersion7().ToString("N");
    }

    private static bool IsAllowedCharacter(char character)
    {
        return char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or ':';
    }
}
