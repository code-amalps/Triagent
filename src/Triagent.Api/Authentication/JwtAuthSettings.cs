using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Triagent.Api.Authentication;

public sealed class JwtAuthSettings
{
    private JwtAuthSettings(string issuer, string audience, byte[]? signingKey, string? authority, int tokenMinutes)
    {
        Issuer = issuer;
        Audience = audience;
        SigningKey = signingKey;
        Authority = authority;
        TokenMinutes = tokenMinutes;
    }

    public string Issuer { get; }
    public string Audience { get; }
    public byte[]? SigningKey { get; }
    public string? Authority { get; }
    public int TokenMinutes { get; }
    public bool UsesDevelopmentIssuer => Authority is null;

    public static JwtAuthSettings FromConfiguration(IConfiguration configuration, IHostEnvironment environment)
    {
        var configuredAuthority = configuration["Auth:Oidc:Authority"]?.Trim();
        var authority = string.IsNullOrEmpty(configuredAuthority) ? null : configuredAuthority.TrimEnd('/');
        var issuer = configuration["Auth:Jwt:Issuer"] ?? "https://triagent.local";
        var audience = configuration["Auth:Jwt:Audience"] ?? "triagent-api";
        var tokenMinutes = int.TryParse(configuration["Auth:Jwt:TokenMinutes"], out var configuredMinutes) ? configuredMinutes : 15;
        if (tokenMinutes is < 1 or > 60) throw new InvalidOperationException("Auth:Jwt:TokenMinutes must be between 1 and 60.");

        if (authority is not null)
        {
            if (!Uri.TryCreate(authority, UriKind.Absolute, out var authorityUri) || authorityUri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("Auth:Oidc:Authority must be an HTTPS URL.");
            return new JwtAuthSettings(issuer, audience, null, authority, tokenMinutes);
        }

        if (!environment.IsDevelopment()) throw new InvalidOperationException("Configure Auth:Oidc:Authority or an environment-provided signing key outside Development.");
        var configuredKey = configuration["Auth:Jwt:SigningKey"];
        var signingKey = configuredKey is null ? RandomNumberGenerator.GetBytes(64) : Encoding.UTF8.GetBytes(configuredKey);
        if (signingKey.Length < 32) throw new InvalidOperationException("Auth:Jwt:SigningKey must contain at least 32 UTF-8 bytes.");
        return new JwtAuthSettings(issuer, audience, signingKey, null, tokenMinutes);
    }

    public TokenValidationParameters CreateValidationParameters()
    {
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = UsesDevelopmentIssuer ? Issuer : null,
            ValidateAudience = true,
            ValidAudience = Audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "name",
            RoleClaimType = ClaimTypes.Role
        };

        if (SigningKey is not null)
        {
            parameters.IssuerSigningKey = new SymmetricSecurityKey(SigningKey);
            parameters.ValidAlgorithms = [SecurityAlgorithms.HmacSha256];
        }

        return parameters;
    }

    public void Configure(JwtBearerOptions options)
    {
        options.RequireHttpsMetadata = true;
        options.MapInboundClaims = false;
        options.TokenValidationParameters = CreateValidationParameters();
        if (Authority is not null) options.Authority = Authority;
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                if (!HasRequiredIdentityClaims(context.Principal))
                {
                    context.Fail("The access token is missing required identity claims.");
                }
                else if (context.Principal?.FindAll(ClaimTypes.Role).Any() != true && context.Principal?.Identity is ClaimsIdentity identity)
                {
                    var roles = context.Principal.FindAll("role").Concat(context.Principal.FindAll("roles")).ToArray();
                    foreach (var role in roles)
                        identity.AddClaim(new Claim(ClaimTypes.Role, role.Value));
                }
                return Task.CompletedTask;
            }
        };
    }

    public static bool HasRequiredIdentityClaims(ClaimsPrincipal? principal)
    {
        var tenant = principal?.FindFirst("tid")?.Value;
        var user = principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? principal?.FindFirst("sub")?.Value;
        return Guid.TryParse(tenant, out var tenantId) && tenantId != Guid.Empty &&
            !string.IsNullOrWhiteSpace(user) &&
            (principal?.FindFirst(ClaimTypes.Role) is not null || principal?.FindFirst("role") is not null || principal?.FindFirst("roles") is not null);
    }
}
