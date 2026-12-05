using System.Text.Json;
using TokenGate.Core.Auth;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;

namespace TokenGate.Api.Middleware;

/// <summary>Authenticates gateway keys for every <c>/v1</c> route and stores the principal.</summary>
public sealed class GatewayAuthenticationMiddleware
{
    public const string PrincipalItemKey = "tg.principal";

    private readonly RequestDelegate _next;
    private readonly ILogger<GatewayAuthenticationMiddleware> _logger;

    public GatewayAuthenticationMiddleware(RequestDelegate next, ILogger<GatewayAuthenticationMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, IApiKeyStore keyStore)
    {
        if (!context.Request.Path.StartsWithSegments("/v1"))
        {
            await _next(context);
            return;
        }

        var authorization = context.Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            await WriteUnauthorizedAsync(context, "Missing bearer token.");
            return;
        }

        var rawKey = authorization["Bearer ".Length..].Trim();
        if (rawKey.Length == 0)
        {
            await WriteUnauthorizedAsync(context, "Missing bearer token.");
            return;
        }

        var principal = await keyStore.FindByHashAsync(ApiKeyHasher.Hash(rawKey), context.RequestAborted);
        if (principal is null)
        {
            _logger.LogWarning("Rejected unknown gateway key with prefix {Prefix}.", ApiKeyHasher.Prefix(rawKey));
            await WriteUnauthorizedAsync(context, "Invalid API key.");
            return;
        }

        context.Items[PrincipalItemKey] = principal;
        await _next(context);
    }

    private static async Task WriteUnauthorizedAsync(HttpContext context, string message)
    {
        var exception = GatewayException.Unauthorized(message);
        context.Response.StatusCode = exception.StatusCode;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(exception.ToEnvelope(), JsonDefaults.Api);
    }
}
