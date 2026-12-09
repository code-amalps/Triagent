using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using Triagent.Infrastructure.Authentication.Allowlisted;

namespace Triagent.Api.Authentication;

public sealed class DevJwtTokenIssuer(JwtAuthSettings settings, TimeProvider timeProvider)
{
    public IssuedToken Issue(AuthenticatedUser user)
    {
        if (!settings.UsesDevelopmentIssuer || settings.SigningKey is null)
            throw new InvalidOperationException("The local token issuer is only available without an OIDC authority.");

        var expiresAt = timeProvider.GetUtcNow().AddMinutes(settings.TokenMinutes);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.UserId.ToString()),
            new Claim("tid", user.TenantId.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim(ClaimTypes.Name, user.DisplayName),
            new Claim("role", user.Role)
        };
        var credentials = new SigningCredentials(new SymmetricSecurityKey(settings.SigningKey), SecurityAlgorithms.HmacSha256);
        var jwt = new JwtSecurityToken(settings.Issuer, settings.Audience, claims, timeProvider.GetUtcNow().UtcDateTime, expiresAt.UtcDateTime, credentials);
        return new IssuedToken(new JwtSecurityTokenHandler().WriteToken(jwt), expiresAt);
    }
}

public sealed record IssuedToken(string AccessToken, DateTimeOffset ExpiresAt);
