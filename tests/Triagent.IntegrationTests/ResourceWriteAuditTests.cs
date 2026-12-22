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
using Testcontainers.PostgreSql;
using Triagent.Api.Authorization;
using Triagent.Api.Resources;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Tools;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class ResourceWriteAuditTests
{
    [Fact]
    public async Task Ticket_create_persists_resource_and_audit_under_the_authenticated_tenant()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_resource_api_test")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var tenantId = Guid.NewGuid();
        var tenantContext = new FixedTenantContext(tenantId);
        var dbOptions = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using (var setup = new TriagentDbContext(dbOptions, tenantContext))
        {
            await setup.Database.MigrateAsync();
            await setup.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenants (id, name, slug, settings) VALUES ({tenantId}, 'Synthetic Tenant', 'resource-api', '{{}}'::jsonb)");
        }

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("test", _ => { });
        builder.Services.AddTriagentAuthorization();
        builder.Services.AddValidatorsFromAssemblyContaining<CreateTicketRequestValidator>();
        builder.Services.AddScoped(typeof(ValidationEndpointFilter<>));
        builder.Services.AddSingleton<ITenantContext>(tenantContext);
        builder.Services.AddScoped<TenantSaveChangesInterceptor>();
        builder.Services.AddDbContext<TriagentDbContext>((services, options) => options.UseNpgsql(postgres.GetConnectionString())
            .AddInterceptors(services.GetRequiredService<TenantSaveChangesInterceptor>()));
        builder.Services.AddScoped<IAuditLog, AuditLogService>();
        builder.Services.AddScoped<IKnowledgeBaseSearch, PostgresKnowledgeBaseSearch>();

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapResourceEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "Operator");

        var response = await client.PostAsJsonAsync("/tickets", new CreateTicketRequest(
            "ACME-1001", "Synthetic status request", "Where is the order?", "ana.silva@example.test", "order_status", "Normal"));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        await using var verify = new TriagentDbContext(dbOptions, tenantContext);
        var ticket = await verify.Tickets.SingleAsync();
        var audit = await verify.AuditEvents.SingleAsync();
        ticket.TenantId.ShouldBe(tenantId);
        ticket.Source.ShouldBe("manual");
        audit.Action.ShouldBe("ticket.created");
        audit.ActorId.ShouldBe("operator-1");
        audit.TenantId.ShouldBe(tenantId);
    }

    private sealed class FixedTenantContext(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId => tenantId;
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
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
