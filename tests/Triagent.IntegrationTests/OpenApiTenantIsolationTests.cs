using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Api.Authentication;
using Triagent.Api.Authorization;
using Triagent.Api.Endpoints;
using Triagent.Api.Tenancy;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Authentication.Allowlisted;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Seeding;
using Triagent.Infrastructure.Tools;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class OpenApiTenantIsolationTests
{
    private static readonly string[] IdPrefixes = ["/users/", "/agents/", "/kb/articles/", "/tickets/", "/executions/", "/approvals/"];

    [Fact]
    public async Task OpenApi_get_endpoints_do_not_expose_tenant_a_rows_to_tenant_b()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_openapi_isolation_test")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var tenantScope = new JobTenantScope();
        var tenantContext = new JobTenantContext(tenantScope);
        var dbOptions = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql(postgres.GetConnectionString())
            .AddInterceptors(new TenantSaveChangesInterceptor(tenantContext))
            .Options;
        await using var setup = new TriagentDbContext(dbOptions, tenantContext);
        await setup.Database.MigrateAsync();
        await new DemoDataSeeder(setup, tenantScope, new Microsoft.AspNetCore.Identity.PasswordHasher<User>(), TimeProvider.System).SeedAsync();

        var tenantA = await setup.Tenants.SingleAsync(row => row.Slug == "acme-retail");
        var tenantB = await setup.Tenants.SingleAsync(row => row.Slug == "globex");
        var tenantAIds = new Dictionary<string, Guid>(StringComparer.Ordinal)
        {
            ["/users/{id}"] = await GetTenantEntityIdAsync(setup, tenantScope, tenantA.Id, "user"),
            ["/agents/{id}"] = await GetTenantEntityIdAsync(setup, tenantScope, tenantA.Id, "agent"),
            ["/kb/articles/{id}"] = await GetTenantEntityIdAsync(setup, tenantScope, tenantA.Id, "article"),
            ["/tickets/{id}"] = Guid.CreateVersion7()
        };

        var tenantATicketId = tenantAIds["/tickets/{id}"];
        var tenantAExecutionId = Guid.CreateVersion7();
        tenantAIds["/executions/{id}"] = tenantAExecutionId;
        var tenantAApprovalId = Guid.CreateVersion7();
        tenantAIds["/approvals/{id}"] = tenantAApprovalId;
        using (tenantScope.Begin(tenantA.Id))
        {
            setup.Tickets.Add(new Ticket
            {
                Id = tenantATicketId, Source = "manual", Subject = "Tenant A isolation fixture", Body = "Synthetic only.",
                CustomerEmail = "viewer@acme-retail.test", Status = "New", CreatedAt = TimeProvider.System.GetUtcNow(), UpdatedAt = TimeProvider.System.GetUtcNow()
            });
            setup.Executions.Add(new Execution
            {
                Id = tenantAExecutionId, TenantId = tenantA.Id, TicketId = tenantATicketId, Status = "AwaitingApproval", Outcome = "None",
                CorrelationId = "tenant-a-execution", AgentConfigSnapshot = JsonDocument.Parse("{}"),
                CreatedAt = TimeProvider.System.GetUtcNow()
            });
            setup.Approvals.Add(new Approval
            {
                Id = tenantAApprovalId, TenantId = tenantA.Id, ExecutionId = tenantAExecutionId, ToolName = "billing.issue_refund",
                ProposedArgs = JsonDocument.Parse("""{"order_id":"ord-tenant-a","amount":10,"currency":"USD","reason_code":"other"}"""),
                ArgsHash = "tenant-a-approval-hash", RiskLevel = "WriteHigh", Reason = "Synthetic approval fixture.",
                PolicyRuleIds = ["POL-050"], Status = "Pending", RequestedAt = TimeProvider.System.GetUtcNow(),
                ExpiresAt = TimeProvider.System.GetUtcNow().AddHours(24)
            });
            setup.AuditEvents.Add(new AuditEvent
            {
                Id = Guid.CreateVersion7(), OccurredAt = TimeProvider.System.GetUtcNow(), ActorType = "User", ActorId = "tenant-a-user",
                Action = "ticket.created", EntityType = "ticket", EntityId = tenantATicketId.ToString(), CorrelationId = "tenant-a-correlation",
                Summary = JsonDocument.Parse("{}")
            });
            await setup.SaveChangesAsync();
        }

        var admin = await GetTenantAdminAsync(setup, tenantScope, tenantB.Id);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Environment.EnvironmentName = Environments.Development;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Issuer"] = "https://triagent.tests",
            ["Auth:Jwt:Audience"] = "triagent-api-tests",
            ["Auth:Jwt:SigningKey"] = "synthetic-test-signing-key-at-least-32-bytes-long-00000000"
        });
        var jwtSettings = JwtAuthSettings.FromConfiguration(builder.Configuration, builder.Environment);
        builder.Services.AddSingleton(jwtSettings);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<DevJwtTokenIssuer>();
        builder.Services.AddSignalR();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IJobTenantScope, JobTenantScope>();
        builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
        builder.Services.AddScoped<TenantSaveChangesInterceptor>();
        builder.Services.AddDbContext<TriagentDbContext>((services, options) => options.UseNpgsql(postgres.GetConnectionString())
            .AddInterceptors(services.GetRequiredService<TenantSaveChangesInterceptor>()));
        builder.Services.AddScoped<IAuditLog, AuditLogService>();
        builder.Services.AddScoped<IKnowledgeBaseSearch, PostgresKnowledgeBaseSearch>();
        builder.Services.AddSingleton<Triagent.Application.Orchestration.IExecutionEventPublisher>(
            Triagent.Application.Orchestration.NoOpExecutionEventPublisher.Instance);
        builder.Services.AddScoped<Triagent.Application.Orchestration.IExecutionPreparer,
            Triagent.Infrastructure.Orchestration.ExecutionPreparer>();
        builder.Services.AddSingleton<Triagent.Application.Jobs.IJobQueue, NoOpJobQueue>();
        var passwordHasher = new PasswordHasher<User>();
        builder.Services.AddSingleton<IPasswordHasher<User>>(passwordHasher);
        builder.Services.AddSingleton(passwordHasher.HashPassword(new User(), "synthetic-openapi-test-dummy-password"));
        builder.Services.AddScoped<AuthenticationUserStore>();
        builder.Services.AddValidatorsFromAssemblyContaining<LoginRequestValidator>();
        builder.Services.AddScoped(typeof(ValidationEndpointFilter<>));
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options => jwtSettings.Configure(options));
        builder.Services.AddTriagentAuthorization();

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapTriagentEndpoints();
        await app.StartAsync();

        var tenantBToken = new DevJwtTokenIssuer(jwtSettings, TimeProvider.System).Issue(new AuthenticatedUser(
            tenantB.Id, admin.Id, admin.Email, admin.DisplayName, admin.Role));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tenantBToken.AccessToken);

        using var openApi = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "triagent.v1.json")));
        var paths = openApi.RootElement.GetProperty("paths").EnumerateObject()
            .ToArray();
        var getEndpoints = paths
            .Where(path => path.Value.TryGetProperty("get", out _))
            .ToArray();
        getEndpoints.ShouldNotBeEmpty();

        foreach (var endpoint in paths.Where(path => path.Name.Contains("{id}", StringComparison.Ordinal)))
        {
            foreach (var method in new[] { "get", "put", "patch", "delete" })
            {
                if (!endpoint.Value.TryGetProperty(method, out _)) continue;
                var requestPath = BuildTenantBProbePath(endpoint.Name, tenantAIds);
                using var request = CreateForeignIdRequest(method, endpoint.Name, requestPath);
                using var response = await client.SendAsync(request);
                response.StatusCode.ShouldBe(HttpStatusCode.NotFound, $"Tenant B could access or mutate tenant A's resource via {method.ToUpperInvariant()} {endpoint.Name}. Response: {await response.Content.ReadAsStringAsync()}");
            }
        }

        foreach (var action in new[] { "approve", "reject" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/approvals/{tenantAApprovalId}/{action}")
            {
                Content = JsonContent.Create(new { note = "tenant-b-attempt" })
            };
            using var response = await client.SendAsync(request);
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, $"Tenant B could decide tenant A's approval via POST /approvals/{{id}}/{action}.");
        }
        using (tenantScope.Begin(tenantA.Id))
        {
            var tenantAApproval = await setup.Approvals.AsNoTracking().SingleAsync(row => row.Id == tenantAApprovalId);
            tenantAApproval.Status.ShouldBe("Pending");
            tenantAApproval.DecidedByUserId.ShouldBeNull();
        }

        foreach (var endpoint in getEndpoints)
        {
            if (endpoint.Name.Contains("{id}", StringComparison.Ordinal)) continue;
            var requestPath = BuildTenantBProbePath(endpoint.Name, tenantAIds);
            using var response = await client.GetAsync(requestPath);
            if (endpoint.Name.Contains("{id}", StringComparison.Ordinal))
            {
                response.StatusCode.ShouldBe(HttpStatusCode.NotFound, $"Tenant B could read tenant A's resource at {endpoint.Name}.");
                continue;
            }

            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"OpenAPI GET endpoint {endpoint.Name} did not return successfully. Response: {await response.Content.ReadAsStringAsync()}");
            var responseBody = await response.Content.ReadAsStringAsync();
            foreach (var tenantAId in tenantAIds.Values)
                responseBody.Contains(tenantAId.ToString(), StringComparison.OrdinalIgnoreCase)
                    .ShouldBeFalse($"Tenant A id appeared in response from {endpoint.Name}.");
        }
    }

    private static async Task<Guid> GetTenantEntityIdAsync(TriagentDbContext db, IJobTenantScope scope, Guid tenantId, string kind)
    {
        using (scope.Begin(tenantId))
        {
            return kind switch
            {
                "user" => await db.Users.Where(user => user.Role == "Admin").Select(user => user.Id).SingleAsync(),
                "agent" => await db.Agents.Select(agent => agent.Id).SingleAsync(),
                "article" => await db.KbArticles.Select(article => article.Id).FirstAsync(),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
        }
    }

    private static async Task<User> GetTenantAdminAsync(TriagentDbContext db, IJobTenantScope scope, Guid tenantId)
    {
        using (scope.Begin(tenantId))
            return await db.Users.SingleAsync(user => user.Role == "Admin");
    }

    private static string BuildTenantBProbePath(string template, IReadOnlyDictionary<string, Guid> tenantAIds)
    {
        foreach (var prefix in IdPrefixes)
        {
            if (template.StartsWith(prefix, StringComparison.Ordinal) && template.Contains("{id}", StringComparison.Ordinal))
                return template.Replace("{id}", tenantAIds[template].ToString(), StringComparison.Ordinal);
        }

        return template switch
        {
            "/kb/search" => "/kb/search?q=refund",
            "/audit-events" => "/audit-events?EntityId=" + tenantAIds["/tickets/{id}"],
            _ => template
        };
    }

    private static HttpRequestMessage CreateForeignIdRequest(string method, string endpoint, string requestPath)
    {
        var request = new HttpRequestMessage(new HttpMethod(method.ToUpperInvariant()), requestPath);
        if (method is "put" or "patch")
        {
            object body = endpoint.StartsWith("/users/", StringComparison.Ordinal)
                ? new { displayName = "Tenant B attempted edit", role = "Admin", isActive = false }
                : endpoint.StartsWith("/agents/", StringComparison.Ordinal)
                    ? new { name = "Tenant B attempted edit", description = "synthetic", systemPrompt = "synthetic", model = "HeuristicMock", temperature = 0.2m, allowedTools = new[] { "helpdesk.add_internal_note" }, isDefault = false, isEnabled = true }
                    : new { title = "Tenant B attempted edit", body = "Synthetic content only.", tags = new[] { "isolation-test" } };
            request.Content = JsonContent.Create(body);
        }
        return request;
    }

    private sealed class JobTenantContext(IJobTenantScope scope) : ITenantContext
    {
        public Guid? TenantId => scope.TenantId;
    }

    private sealed class NoOpJobQueue : Triagent.Application.Jobs.IJobQueue
    {
        public Task<Guid> EnqueueAsync(Guid tenantId, string type, string payloadJson, string correlationId,
            int maxAttempts = 5, CancellationToken cancellationToken = default) => Task.FromResult(Guid.NewGuid());

        public Task<Triagent.Application.Jobs.JobLease?> ClaimNextAsync(string workerId, TimeSpan leaseDuration,
            CancellationToken cancellationToken = default) => throw new NotSupportedException("This isolation probe does not claim jobs.");

        public Task<bool> HeartbeatAsync(Guid jobId, string workerId, TimeSpan leaseDuration,
            CancellationToken cancellationToken = default) => throw new NotSupportedException("This isolation probe does not lease jobs.");

        public Task<bool> CompleteAsync(Guid jobId, string workerId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("This isolation probe does not complete jobs.");

        public Task<Triagent.Application.Jobs.JobFailureResult?> FailAsync(Guid jobId, string workerId, string safeErrorCode,
            CancellationToken cancellationToken = default) => throw new NotSupportedException("This isolation probe does not fail jobs.");

        public Task<Triagent.Application.Jobs.JobPage> ListAsync(Guid tenantId, string? status, int page, int pageSize,
            CancellationToken cancellationToken = default) => Task.FromResult(new Triagent.Application.Jobs.JobPage([], 0, page, pageSize));

        public Task<Triagent.Application.Jobs.JobReplayResult> ReplayAsync(Guid tenantId, Guid jobId,
            CancellationToken cancellationToken = default) => Task.FromResult(Triagent.Application.Jobs.JobReplayResult.NotFound());

        public Task<bool> AttachExecutionAsync(Guid jobId, Guid tenantId, Guid executionId,
            CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
