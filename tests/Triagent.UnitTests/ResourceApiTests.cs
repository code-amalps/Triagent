using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Triagent.Api.Authorization;
using Triagent.Api.Resources;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ResourceApiTests
{
    [Fact]
    public async Task Ticket_creation_enforces_operator_role_and_validates_the_request()
    {
        await using var app = await CreateAppAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "Viewer");
        var request = new CreateTicketRequest(null, "Subject", "Body", "customer@example.test", null, null);

        var forbidden = await client.PostAsJsonAsync("/tickets", request);
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", "Operator");
        var invalid = await client.PostAsJsonAsync("/tickets", request with { CustomerEmail = "invalid" });
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private static async Task<WebApplication> CreateAppAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("test", _ => { });
        builder.Services.AddTriagentAuthorization();
        builder.Services.AddValidatorsFromAssemblyContaining<CreateTicketRequestValidator>();
        builder.Services.AddScoped(typeof(ValidationEndpointFilter<>));
        builder.Services.AddSingleton<ITenantContext>(new FixedTenantContext(Guid.NewGuid()));
        builder.Services.AddDbContext<TriagentDbContext>(options => options.UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused"));
        builder.Services.AddScoped<IAuditLog, NoOpAuditLog>();
        builder.Services.AddSingleton<IKnowledgeBaseSearch, NoOpKnowledgeBaseSearch>();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapResourceEndpoints();
        await app.StartAsync();
        return app;
    }

    private sealed class FixedTenantContext(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId => tenantId;
    }

    private sealed class NoOpAuditLog : IAuditLog
    {
        public void Write(AuditWriteRequest entry) => throw new NotSupportedException("The validator should reject the request first.");
        public Task<AuditEventPage> ReadAsync(AuditEventFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuditEventPage([], 0, filter.Page, filter.PageSize));
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].FirstOrDefault() ?? "Operator";
            var claims = new[] { new Claim("sub", "operator-1"), new Claim(ClaimTypes.Role, role) };
            var identity = new ClaimsIdentity(claims, "test");
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
