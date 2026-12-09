using TokenGate.Core.Auth;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;
using TokenGate.Persistence.Auth;

namespace TokenGate.Api.Middleware;

/// <summary>Authenticates gateway keys for <c>/v1</c> and admin or viewer keys for <c>/admin</c>.</summary>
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

    public async Task InvokeAsync(
        HttpContext context,
        IApiKeyStore keyStore,
        ApiKeyUsageTracker usageTracker)
    {
        var isAdminPath = context.Request.Path.StartsWithSegments("/admin");
        var isSetupPath = context.Request.Path.StartsWithSegments("/admin/v1/setup");

        if (isSetupPath)
        {
            await _next(context);
            return;
        }

        if (!isAdminPath && !context.Request.Path.StartsWithSegments("/v1"))
        {
            await _next(context);
            return;
        }

        var authorization = context.Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            await WriteErrorAsync(context, GatewayException.Unauthorized("Missing bearer token."));
            return;
        }

        var rawKey = authorization["Bearer ".Length..].Trim();
        if (rawKey.Length == 0)
        {
            await WriteErrorAsync(context, GatewayException.Unauthorized("Missing bearer token."));
            return;
        }

        var principal = await keyStore.FindByHashAsync(ApiKeyHasher.Hash(rawKey), context.RequestAborted);
        if (principal is null)
        {
            _logger.LogWarning("Rejected unknown gateway key with prefix {Prefix}.", ApiKeyHasher.Prefix(rawKey));
            await WriteErrorAsync(context, GatewayException.Unauthorized("Invalid API key."));
            return;
        }

        if (isAdminPath && !principal.CanReadAdmin)
        {
            await WriteErrorAsync(context, GatewayException.Forbidden("An admin or viewer key is required for this endpoint."));
            return;
        }

        if (isAdminPath && !principal.IsAdmin && !IsReadMethod(context.Request.Method))
        {
            await WriteErrorAsync(context, GatewayException.Forbidden("A viewer key is read-only."));
            return;
        }

        if (!isAdminPath && principal.IsViewer)
        {
            await WriteErrorAsync(context, GatewayException.Forbidden("A viewer key cannot call the gateway API."));
            return;
        }

        usageTracker.MarkUsed(principal.KeyId);
        context.Items[PrincipalItemKey] = principal;
        await _next(context);
    }

    private static bool IsReadMethod(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method);

    private static async Task WriteErrorAsync(HttpContext context, GatewayException exception)
    {
        context.Response.StatusCode = exception.StatusCode;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(exception.ToEnvelope(), JsonDefaults.Api);
    }
}
