using Microsoft.AspNetCore.Authentication.JwtBearer;
using Triagent.Application.Orchestration;

namespace Triagent.Api.Realtime;

/// <summary>
/// WebSocket clients cannot set an Authorization header, so the hub accepts the JWT from the
/// access_token query string only on the /hubs/executions path (docs/05-API-CONTRACT.md).
/// </summary>
public static class ExecutionHubAuthentication
{
    public const string AccessTokenQueryParameter = "access_token";

    public static string? ResolveAccessToken(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Request.Path.StartsWithSegments(ExecutionEventGroups.HubPath, StringComparison.OrdinalIgnoreCase))
            return null;
        var token = context.Request.Query[AccessTokenQueryParameter].ToString();
        return string.IsNullOrWhiteSpace(token) ? null : token;
    }

    public static Task OnMessageReceived(MessageReceivedContext context)
    {
        var token = ResolveAccessToken(context.HttpContext);
        if (token is not null) context.Token = token;
        return Task.CompletedTask;
    }

    public static JwtBearerEvents PrependTo(JwtBearerEvents? existing)
    {
        var tokenValidated = existing?.OnTokenValidated;
        return new JwtBearerEvents
        {
            OnMessageReceived = OnMessageReceived,
            OnTokenValidated = tokenValidated ?? (static _ => Task.CompletedTask)
        };
    }
}
