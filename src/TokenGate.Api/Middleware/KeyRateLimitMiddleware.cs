using Microsoft.Extensions.Options;
using TokenGate.Api.Auth;
using TokenGate.Api.RateLimiting;
using TokenGate.Core.Auth;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;

namespace TokenGate.Api.Middleware;

/// <summary>
/// Applies the per-key rate limit after authentication. The limit covers <c>/v1</c> traffic only;
/// health, readiness, documentation and admin endpoints are not throttled here. Rejected requests
/// receive the OpenAI error envelope plus standard rate-limit headers.
/// </summary>
public sealed class KeyRateLimitMiddleware
{
    public const string LimitHeader = "x-ratelimit-limit-requests";
    public const string RemainingHeader = "x-ratelimit-remaining-requests";
    public const string ResetHeader = "x-ratelimit-reset-requests";

    private readonly RequestDelegate _next;
    private readonly KeyRateLimiter _limiter;
    private readonly RateLimitOptions _options;

    public KeyRateLimitMiddleware(
        RequestDelegate next,
        KeyRateLimiter limiter,
        IOptions<RateLimitOptions> options)
    {
        _next = next;
        _limiter = limiter;
        _options = options.Value;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!_options.Enabled || !context.Request.Path.StartsWithSegments("/v1"))
        {
            await _next(context);
            return;
        }

        if (context.Items[GatewayAuthenticationMiddleware.PrincipalItemKey] is not GatewayPrincipal principal)
        {
            await _next(context);
            return;
        }

        var decision = _limiter.Acquire(principal.KeyId, _options);
        context.Response.Headers[LimitHeader] = decision.Limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        context.Response.Headers[RemainingHeader] = decision.Remaining.ToString(System.Globalization.CultureInfo.InvariantCulture);
        context.Response.Headers[ResetHeader] = decision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "s";

        if (decision.Allowed)
        {
            await _next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = decision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(
            OpenAiErrorEnvelope.Create(
                "Rate limit exceeded for this API key. Retry after the number of seconds in the Retry-After header.",
                "rate_limit_error",
                "rate_limit_exceeded"),
            JsonDefaults.Api);
    }
}
