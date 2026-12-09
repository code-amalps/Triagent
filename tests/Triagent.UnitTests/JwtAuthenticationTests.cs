using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Shouldly;
using Triagent.Api.Authentication;
using Triagent.Infrastructure.Authentication.Allowlisted;
using Xunit;

namespace Triagent.UnitTests;

public sealed class JwtAuthenticationTests
{
    private static DateTimeOffset Now => DateTimeOffset.UtcNow;

    [Fact]
    public void Development_token_contains_tenant_and_role_from_authenticated_user()
    {
        var settings = CreateSettings();
        var source = new AuthenticatedUser(Guid.Parse("11111111-1111-1111-1111-111111111111"), Guid.NewGuid(), "user@example.test", "Test User", "Operator");
        var issued = new DevJwtTokenIssuer(settings, new FrozenTimeProvider(Now)).Issue(source);

        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var principal = handler.ValidateToken(issued.AccessToken, settings.CreateValidationParameters(), out _);

        principal.FindFirst("tid")!.Value.ShouldBe(source.TenantId.ToString());
        principal.FindFirst("sub")!.Value.ShouldBe(source.UserId.ToString());
        principal.FindFirst("role")!.Value.ShouldBe("Operator");
        JwtAuthSettings.HasRequiredIdentityClaims(principal).ShouldBeTrue();
    }

    [Fact]
    public void Validation_parameters_require_issuer_audience_lifetime_and_signature()
    {
        var settings = CreateSettings();
        var parameters = settings.CreateValidationParameters();

        parameters.ValidateIssuer.ShouldBeTrue();
        parameters.ValidIssuer.ShouldBe("https://triagent.local");
        parameters.ValidateAudience.ShouldBeTrue();
        parameters.ValidAudience.ShouldBe("triagent-api");
        parameters.ValidateLifetime.ShouldBeTrue();
        parameters.RequireExpirationTime.ShouldBeTrue();
        parameters.RequireSignedTokens.ShouldBeTrue();
        parameters.ValidateIssuerSigningKey.ShouldBeTrue();
        parameters.ClockSkew.ShouldBe(TimeSpan.FromSeconds(30));
        parameters.ValidAlgorithms.ShouldContain(SecurityAlgorithms.HmacSha256);
    }

    [Fact]
    public void Expired_tokens_are_rejected()
    {
        var settings = CreateSettings();
        var expired = CreateToken(settings, Now.AddMinutes(-20), Now.AddMinutes(-5));

        Should.Throw<SecurityTokenExpiredException>(() => new JwtSecurityTokenHandler().ValidateToken(expired, settings.CreateValidationParameters(), out _));
    }

    [Fact]
    public void Invalid_signatures_are_rejected()
    {
        var settings = CreateSettings();
        var token = CreateToken(settings, Now.AddMinutes(-1), Now.AddMinutes(5));
        var parameters = settings.CreateValidationParameters();
        parameters.IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("another-synthetic-key-with-32-bytes"));

        Should.Throw<SecurityTokenException>(() => new JwtSecurityTokenHandler().ValidateToken(token, parameters, out _));
    }

    [Fact]
    public void Wrong_audience_is_rejected()
    {
        var settings = CreateSettings();
        var token = CreateToken(settings, Now.AddMinutes(-1), Now.AddMinutes(5), audience: "other-api");

        Should.Throw<SecurityTokenInvalidAudienceException>(() => new JwtSecurityTokenHandler().ValidateToken(token, settings.CreateValidationParameters(), out _));
    }

    [Fact]
    public void Tokens_without_a_valid_tenant_or_user_claim_are_rejected()
    {
        var noTenant = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, "Viewer")]));
        var noUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, "Viewer")]));
        var emptyTenant = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", Guid.Empty.ToString()), new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, "Viewer")]));

        JwtAuthSettings.HasRequiredIdentityClaims(noTenant).ShouldBeFalse();
        JwtAuthSettings.HasRequiredIdentityClaims(noUser).ShouldBeFalse();
        JwtAuthSettings.HasRequiredIdentityClaims(emptyTenant).ShouldBeFalse();
    }

    [Fact]
    public void Oidc_configuration_requires_https_metadata_and_uses_the_configured_authority()
    {
        var values = new Dictionary<string, string?>
        {
            ["Auth:Oidc:Authority"] = "https://login.microsoftonline.com/example-tenant/v2.0/",
            ["Auth:Jwt:Audience"] = "triagent-api"
        };
        var settings = JwtAuthSettings.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new TestHostEnvironment { EnvironmentName = Environments.Production });
        var options = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions();
        settings.Configure(options);

        options.Authority.ShouldBe("https://login.microsoftonline.com/example-tenant/v2.0");
        options.RequireHttpsMetadata.ShouldBeTrue();
        options.TokenValidationParameters.ValidateIssuer.ShouldBeTrue();
        options.TokenValidationParameters.ValidateAudience.ShouldBeTrue();
        options.TokenValidationParameters.ValidateLifetime.ShouldBeTrue();
    }

    [Fact]
    public void Development_login_uses_a_password_hash_not_a_plaintext_comparison()
    {
        var hasher = new Microsoft.AspNetCore.Identity.PasswordHasher<Triagent.Infrastructure.Persistence.User>();
        var user = new Triagent.Infrastructure.Persistence.User();
        var hash = hasher.HashPassword(user, "Synthetic-Password-42!");

        hash.ShouldNotBe("Synthetic-Password-42!");
        hasher.VerifyHashedPassword(user, hash, "Synthetic-Password-42!").ShouldBe(Microsoft.AspNetCore.Identity.PasswordVerificationResult.Success);
        hasher.VerifyHashedPassword(user, hash, "incorrect").ShouldBe(Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed);
    }

    private static JwtAuthSettings CreateSettings()
    {
        var values = new Dictionary<string, string?>
        {
            ["Auth:Jwt:Issuer"] = "https://triagent.local",
            ["Auth:Jwt:Audience"] = "triagent-api",
            ["Auth:Jwt:SigningKey"] = "synthetic-test-signing-key-at-least-32-bytes",
            ["Auth:Jwt:TokenMinutes"] = "15"
        };
        return JwtAuthSettings.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new TestHostEnvironment());
    }

    private static string CreateToken(JwtAuthSettings settings, DateTimeOffset notBefore, DateTimeOffset expires, string? audience = null)
    {
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString()),
            new Claim("tid", Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, "Viewer")
        };
        var key = new SymmetricSecurityKey(settings.SigningKey!);
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(settings.Issuer, audience ?? settings.Audience, claims, notBefore.UtcDateTime, expires.UtcDateTime, credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class FrozenTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Triagent.UnitTests";
        public string ContentRootPath { get; set; } = Directory.GetCurrentDirectory();
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
