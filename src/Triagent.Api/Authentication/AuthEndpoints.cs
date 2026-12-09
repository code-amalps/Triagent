using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Triagent.Infrastructure.Authentication.Allowlisted;
using Triagent.Api.Authorization;
using Triagent.Api.Validation;

namespace Triagent.Api.Authentication;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app)
    {
        app.MapGet("/auth/me", (ClaimsPrincipal user) => Results.Ok(new UserIdentityResponse(
            user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub"),
            user.FindFirstValue("tid"),
            user.FindFirstValue(ClaimTypes.Email) ?? user.FindFirstValue("email"),
            user.FindFirstValue(ClaimTypes.Name) ?? user.FindFirstValue("name"),
            user.FindFirstValue(ClaimTypes.Role) ?? user.FindFirstValue("role") ?? user.FindFirstValue("roles"))))
            .Produces<UserIdentityResponse>()
            .RequireAuthorization(AuthorizationPolicies.Viewer);

        var settings = app.Services.GetRequiredService<JwtAuthSettings>();
        if (!app.Environment.IsDevelopment() || !settings.UsesDevelopmentIssuer) return;

        app.MapPost("/auth/login", async (LoginRequest request, AuthenticationUserStore userStore, DevJwtTokenIssuer tokenIssuer, CancellationToken cancellationToken) =>
        {
            var authenticatedUser = await userStore.AuthenticateAsync(request.TenantSlug ?? "", request.Email ?? "", request.Password ?? "", cancellationToken);
            if (authenticatedUser is null) return Results.Unauthorized();
            var token = tokenIssuer.Issue(authenticatedUser);
            return Results.Ok(new LoginResponse(token.AccessToken, token.ExpiresAt));
        }).AllowAnonymous().Produces<LoginResponse>().ProducesProblem(StatusCodes.Status401Unauthorized)
          .RequireRateLimiting("login").AddEndpointFilter<ValidationEndpointFilter<LoginRequest>>();
    }
}

public sealed record LoginRequest(string? Email, string? Password, string? TenantSlug);
public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt);
public sealed record UserIdentityResponse(string? UserId, string? TenantId, string? Email, string? DisplayName, string? Role);
