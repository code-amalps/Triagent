using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Triagent.Api.Authorization;
using Triagent.Api.Endpoints;
using Triagent.Api.Authentication;
using Triagent.Application.Auditing;
using Triagent.Application.Jobs;
using Triagent.Application.Orchestration;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Authentication.Allowlisted;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class AuthorizationTests
{
    [Theory]
    [InlineData("Viewer", "Viewer", true)]
    [InlineData("Viewer", "Operator", true)]
    [InlineData("Viewer", "Approver", true)]
    [InlineData("Viewer", "Admin", true)]
    [InlineData("Operator", "Operator", true)]
    [InlineData("Operator", "Approver", true)]
    [InlineData("Operator", "Admin", true)]
    [InlineData("Approver", "Approver", true)]
    [InlineData("Approver", "Operator", false)]
    [InlineData("Approver", "Admin", true)]
    [InlineData("Admin", "Admin", true)]
    [InlineData("Admin", "Operator", false)]
    public async Task Role_policies_enforce_the_expected_matrix(string policy, string role, bool expected)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTriagentAuthorization();
        using var provider = services.BuildServiceProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));

        (await authorization.AuthorizeAsync(principal, policy)).Succeeded.ShouldBe(expected);
    }

    [Fact]
    public async Task Every_mapped_route_declares_authorization_or_is_on_the_anonymous_allowlist()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.Services.AddSignalR();
        builder.Services.AddTriagentAuthorization();
        builder.Services.AddSingleton(JwtAuthSettings.FromConfiguration(builder.Configuration, builder.Environment));
        builder.Services.AddScoped<AuthenticationUserStore>(_ => throw new NotSupportedException("This metadata test does not execute endpoints."));
        builder.Services.AddScoped<DevJwtTokenIssuer>(_ => throw new NotSupportedException("This metadata test does not execute endpoints."));
        builder.Services.AddScoped<IAuditLog>(_ => throw new NotSupportedException("This metadata test does not execute endpoints."));
        builder.Services.AddScoped<TriagentDbContext>(_ => throw new NotSupportedException("This metadata test does not execute endpoints."));
        builder.Services.AddScoped<ITenantContext>(_ => throw new NotSupportedException("This metadata test does not execute endpoints."));
        builder.Services.AddScoped<IKnowledgeBaseSearch>(_ => throw new NotSupportedException("This metadata test does not execute endpoints."));
        builder.Services.AddScoped<IExecutionPreparer>(_ => throw new NotSupportedException("This metadata test does not execute endpoints."));
        builder.Services.AddScoped<IJobQueue>(_ => throw new NotSupportedException("This metadata test does not execute endpoints."));
        builder.Services.AddSingleton<IExecutionEventPublisher>(NoOpExecutionEventPublisher.Instance);
        builder.Services.AddSingleton(TimeProvider.System);
        await using var app = builder.Build();
        app.MapTriagentEndpoints();

        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToArray();
        endpoints.ShouldNotBeEmpty();
        var anonymousAllowlist = new HashSet<string>(StringComparer.Ordinal) { "/auth/login", "/health/live", "/health/ready", "/webhooks/tickets" };

        foreach (var endpoint in endpoints)
        {
            var route = endpoint.RoutePattern.RawText;
            var isAnonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            if (isAnonymous)
            {
                anonymousAllowlist.ShouldContain(route);
                continue;
            }

            endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .ShouldContain(metadata => !string.IsNullOrWhiteSpace(metadata.Policy));
        }

        endpoints.Select(endpoint => endpoint.RoutePattern.RawText).ShouldContain("/auth/me");
        endpoints.Select(endpoint => endpoint.RoutePattern.RawText).ShouldContain("/auth/login");
        endpoints.Select(endpoint => endpoint.RoutePattern.RawText).ShouldContain("/audit-events");
        endpoints.Select(endpoint => endpoint.RoutePattern.RawText).ShouldContain("/audit-events/export");
        endpoints.Select(endpoint => endpoint.RoutePattern.RawText).ShouldContain("/tickets/import");
        AuthorizationPolicyFor(endpoints, "GET", "/tickets").ShouldBe(AuthorizationPolicies.Viewer);
        AuthorizationPolicyFor(endpoints, "POST", "/tickets").ShouldBe(AuthorizationPolicies.Operator);
        AuthorizationPolicyFor(endpoints, "POST", "/agents").ShouldBe(AuthorizationPolicies.Admin);
        AuthorizationPolicyFor(endpoints, "GET", "/agents").ShouldBe(AuthorizationPolicies.Operator);
        AuthorizationPolicyFor(endpoints, "GET", "/audit-events").ShouldBe(AuthorizationPolicies.Viewer);
        AuthorizationPolicyFor(endpoints, "GET", "/audit-events/export").ShouldBe(AuthorizationPolicies.Viewer);
        AuthorizationPolicyFor(endpoints, "GET", "/executions").ShouldBe(AuthorizationPolicies.Viewer);
        AuthorizationPolicyFor(endpoints, "GET", "/executions/{id:guid}").ShouldBe(AuthorizationPolicies.Viewer);
        AuthorizationPolicyFor(endpoints, "POST", "/executions/{id:guid}/cancel").ShouldBe(AuthorizationPolicies.Operator);
        AuthorizationPolicyFor(endpoints, "POST", "/executions/{id:guid}/retry").ShouldBe(AuthorizationPolicies.Operator);
        AuthorizationPolicyFor(endpoints, "GET", "/approvals").ShouldBe(AuthorizationPolicies.Approver);
        AuthorizationPolicyFor(endpoints, "GET", "/approvals/{id:guid}").ShouldBe(AuthorizationPolicies.Approver);
        AuthorizationPolicyFor(endpoints, "POST", "/approvals/{id:guid}/approve").ShouldBe(AuthorizationPolicies.Approver);
        AuthorizationPolicyFor(endpoints, "POST", "/approvals/{id:guid}/reject").ShouldBe(AuthorizationPolicies.Approver);
        AuthorizationPolicyFor(endpoints, "GET", "/admin/jobs").ShouldBe(AuthorizationPolicies.Admin);
        AuthorizationPolicyFor(endpoints, "POST", "/admin/jobs/{id:guid}/replay").ShouldBe(AuthorizationPolicies.Admin);
        AuthorizationPolicyFor(endpoints, "POST", "/tickets/{id:guid}/run").ShouldBe(AuthorizationPolicies.Operator);
        var hub = endpoints.SingleOrDefault(endpoint => endpoint.RoutePattern.RawText == "/hubs/executions");
        hub.ShouldNotBeNull();
        hub!.Metadata.GetOrderedMetadata<IAuthorizeData>().ShouldContain(metadata => metadata.Policy == AuthorizationPolicies.Viewer);
    }

    private static string? AuthorizationPolicyFor(IEnumerable<RouteEndpoint> endpoints, string method, string route) =>
        endpoints.Single(endpoint => endpoint.RoutePattern.RawText == route && endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) == true)
            .Metadata.GetOrderedMetadata<IAuthorizeData>().FirstOrDefault()?.Policy;
}
