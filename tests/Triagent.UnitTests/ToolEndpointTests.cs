using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Triagent.Api.Authorization;
using Triagent.Api.Resources;
using Triagent.Application.Auditing;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ToolEndpointTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid OtherTenantId = Guid.Parse("22222222-2222-4222-8222-222222222222");

    [Fact]
    public async Task Tools_endpoint_merges_registry_with_the_current_tenant_policy()
    {
        await using var app = await CreateAppAsync();
        var updatedAt = DateTimeOffset.Parse("2026-12-22T10:00:00Z");
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
            db.ToolPolicies.AddRange(
                new ToolPolicy
                {
                    Id = Guid.NewGuid(), TenantId = TenantId, ToolName = "helpdesk.add_internal_note",
                    Enabled = false, RequiresApprovalOverride = true, MaxPerHour = 7, UpdatedAt = updatedAt
                },
                new ToolPolicy
                {
                    Id = Guid.NewGuid(), TenantId = TenantId, ToolName = "billing.issue_refund",
                    Enabled = true, RequiresApprovalOverride = null, MaxPerHour = 25, UpdatedAt = updatedAt
                },
                new ToolPolicy
                {
                    Id = Guid.NewGuid(), TenantId = TenantId, ToolName = "billing.apply_credit",
                    Enabled = true, RequiresApprovalOverride = false, MaxPerHour = null, UpdatedAt = updatedAt
                },
                new ToolPolicy
                {
                    Id = Guid.NewGuid(), TenantId = OtherTenantId, ToolName = "crm.find_customer",
                    Enabled = false, RequiresApprovalOverride = true, MaxPerHour = 1, UpdatedAt = updatedAt
                },
                new ToolPolicy
                {
                    Id = Guid.NewGuid(), TenantId = OtherTenantId, ToolName = "kb.search",
                    Enabled = false, RequiresApprovalOverride = true, MaxPerHour = 1, UpdatedAt = updatedAt
                });
            await db.SaveChangesAsync();
            (await db.ToolPolicies.CountAsync()).ShouldBe(3);
        }

        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "Operator");

        var response = await client.GetAsync("/tools");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var tools = await response.Content.ReadFromJsonAsync<ToolRegistryItemResponse[]>(WebJson);
        tools.ShouldNotBeNull();
        tools.Length.ShouldBe(ToolRegistry.All.Count);
        tools.Select(tool => tool.Name).ShouldBe(ToolRegistry.All.Select(tool => tool.Name));

        var internalNote = tools.Single(tool => tool.Name == "helpdesk.add_internal_note");
        internalNote.Connector.ShouldBe("helpdesk");
        internalNote.Risk.ShouldBe(ToolRiskLevels.WriteLow);
        internalNote.PlanEligible.ShouldBeTrue();
        internalNote.Enabled.ShouldBeFalse();
        internalNote.RequiresApproval.ShouldBeTrue();
        internalNote.RequiresApprovalOverride.ShouldBe(true);
        internalNote.MaxPerHour.ShouldBe(7);
        internalNote.PolicyUpdatedAt.ShouldBe(updatedAt);
        internalNote.ArgsSchema.GetProperty("type").GetString().ShouldBe("object");

        var refund = tools.Single(tool => tool.Name == "billing.issue_refund");
        refund.Risk.ShouldBe(ToolRiskLevels.WriteHigh);
        refund.Enabled.ShouldBeTrue();
        refund.RequiresApproval.ShouldBeTrue();
        refund.RequiresApprovalOverride.ShouldBeNull();
        refund.MaxPerHour.ShouldBe(25);

        var credit = tools.Single(tool => tool.Name == "billing.apply_credit");
        credit.RequiresApproval.ShouldBeTrue();
        credit.RequiresApprovalOverride.ShouldBe(false);

        var crm = tools.Single(tool => tool.Name == "crm.find_customer");
        crm.Enabled.ShouldBeTrue();
        crm.RequiresApproval.ShouldBeFalse();
        crm.RequiresApprovalOverride.ShouldBeNull();
        crm.MaxPerHour.ShouldBeNull();
        crm.PolicyUpdatedAt.ShouldBeNull();
        crm.PlanEligible.ShouldBeFalse();

        var kb = tools.Single(tool => tool.Name == "kb.search");
        kb.Enabled.ShouldBeTrue();
        kb.RequiresApproval.ShouldBeFalse();
        kb.MaxPerHour.ShouldBeNull();

        var reply = tools.Single(tool => tool.Name == "helpdesk.add_reply");
        reply.RequiresApproval.ShouldBeTrue();
        reply.RequiresApprovalOverride.ShouldBeNull();

        foreach (var tool in tools)
        {
            tool.Description.ShouldNotBeNullOrWhiteSpace();
            tool.ArgsSchema.GetProperty("type").GetString().ShouldBe("object");
        }
    }

    [Fact]
    public async Task Tools_endpoint_requires_operator_role()
    {
        await using var app = await CreateAppAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "Viewer");

        var response = await client.GetAsync("/tools");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static async Task<WebApplication> CreateAppAsync()
    {
        var databaseName = $"tools-api-{Guid.NewGuid():N}";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, RoleAuthenticationHandler>("test", _ => { });
        builder.Services.AddTriagentAuthorization();
        builder.Services.AddSingleton<ITenantContext>(new FixedTenantContext(TenantId));
        builder.Services.AddScoped<IAuditLog, NoOpAuditLog>();
        builder.Services.AddSingleton<IKnowledgeBaseSearch, NoOpKnowledgeBaseSearch>();
        builder.Services.AddDbContext<TriagentDbContext>(options => options.UseInMemoryDatabase(databaseName));
        builder.Services.RemoveAll<TriagentDbContext>();
        builder.Services.AddScoped<TriagentDbContext>(provider => new ToolTestDbContext(
            provider.GetRequiredService<DbContextOptions<TriagentDbContext>>(),
            provider.GetRequiredService<ITenantContext>()));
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
        public void Write(AuditWriteRequest entry) => throw new NotSupportedException("GET /tools does not write audit events.");
        public Task<AuditEventPage> ReadAsync(AuditEventFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuditEventPage([], 0, filter.Page, filter.PageSize));
    }

    private sealed class RoleAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].FirstOrDefault() ?? "Operator";
            var identity = new ClaimsIdentity(
                [new Claim("sub", "operator-1"), new Claim(ClaimTypes.Role, role)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
