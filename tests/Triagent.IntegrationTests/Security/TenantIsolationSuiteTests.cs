using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Api.Authentication;
using Triagent.Api.Authorization;
using Triagent.Api.Endpoints;
using Triagent.Api.Jobs;
using Triagent.Api.Realtime;
using Triagent.Api.Resources;
using Triagent.Api.Tenancy;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Connectors;
using Triagent.Application.Jobs;
using Triagent.Application.Orchestration;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Authentication.Allowlisted;
using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Jobs;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Seeding;
using Triagent.Infrastructure.Tools;
using Triagent.Worker;
using Xunit;

namespace Triagent.IntegrationTests.Security;

/// <summary>
/// SEC-001..SEC-003 full tenant-isolation suite (docs/07 T-03, docs/09 section 2 G5, docs/13 M4-S09).
/// SEC-001 enumerates every operation in the committed OpenAPI contract and probes it as tenant B
/// against tenant A ids, rows and markers, plus tenant-A snapshot equality. SEC-002 proves SignalR
/// negotiate authentication and tenant-group routing isolation. SEC-003 proves job-queue/worker tenant
/// scoping and audit log/CSV export isolation on PostgreSQL.
/// </summary>
public sealed class TenantIsolationSuiteTests
{
    private const string TenantAMarker = "zqxonlymarker";
    private static readonly string[] TenantAMarkers =
    [
        "acme-retail", "tenant-a-only", TenantAMarker, "admin@acme-retail.test"
    ];

    [Fact]
    public async Task Sec001_tenant_b_cannot_access_tenant_a_data_on_any_openapi_endpoint()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_tenant_isolation_sec001")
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
        var passwordHasher = new PasswordHasher<User>();

        Tenant tenantA;
        Tenant tenantB;
        User tenantAAdmin;
        User tenantBAdmin;
        Guid tenantATicketId;
        Guid tenantAExecutionId;
        Guid tenantAApprovalId;
        Guid tenantAConnectorId;
        Guid tenantAMarkerArticleId;
        Guid tenantAAuditId;

        await using (var setup = new TriagentDbContext(dbOptions, tenantContext))
        {
            await setup.Database.MigrateAsync();
            await new DemoDataSeeder(setup, tenantScope, passwordHasher, TimeProvider.System).SeedAsync();
            tenantA = await setup.Tenants.SingleAsync(row => row.Slug == "acme-retail");
            tenantB = await setup.Tenants.SingleAsync(row => row.Slug == "globex");
            var now = TimeProvider.System.GetUtcNow();
            tenantATicketId = Guid.CreateVersion7();
            tenantAExecutionId = Guid.CreateVersion7();
            tenantAApprovalId = Guid.CreateVersion7();
            tenantAConnectorId = Guid.CreateVersion7();
            tenantAMarkerArticleId = Guid.CreateVersion7();
            tenantAAuditId = Guid.CreateVersion7();

            using (tenantScope.Begin(tenantA.Id))
            {
                tenantAAdmin = await setup.Users.SingleAsync(user => user.Role == "Admin");
                setup.KbArticles.Add(new KbArticle
                {
                    Id = tenantAMarkerArticleId, Title = $"{TenantAMarker} tenant-a-only article",
                    Body = $"{TenantAMarker} tenant-a-only body that must never appear for another tenant.",
                    Tags = ["tenant-a-only"], UpdatedAt = now
                });
                var policy = await setup.ToolPolicies.SingleAsync(row => row.ToolName == "billing.issue_refund");
                policy.Enabled = false;
                policy.MaxPerHour = 77;
                policy.UpdatedAt = now;
                setup.Tickets.Add(new Ticket
                {
                    Id = tenantATicketId, ExternalId = "TENANT-A-EXT-001", Source = "manual",
                    Subject = $"{TenantAMarker} tenant-a-only subject", Body = $"{TenantAMarker} tenant-a-only body",
                    CustomerEmail = "tenant-a-only-customer@acme-retail.test", Status = "New", CreatedAt = now, UpdatedAt = now
                });
                setup.Executions.Add(new Execution
                {
                    Id = tenantAExecutionId, TenantId = tenantA.Id, TicketId = tenantATicketId, Status = "AwaitingApproval",
                    Outcome = "None", CorrelationId = "tenant-a-only-exec-corr",
                    AgentConfigSnapshot = JsonDocument.Parse("""{"tenantMarker":"tenant-a-only"}"""), CreatedAt = now
                });
                setup.Approvals.Add(new Approval
                {
                    Id = tenantAApprovalId, TenantId = tenantA.Id, ExecutionId = tenantAExecutionId, ToolName = "billing.issue_refund",
                    ProposedArgs = JsonDocument.Parse("""{"order_id":"ord-tenant-a","amount":10,"currency":"USD","reason_code":"other"}"""),
                    ArgsHash = "tenant-a-only-hash", RiskLevel = "WriteHigh", Reason = "Tenant A marker reason.",
                    PolicyRuleIds = ["POL-050"], Status = "Pending", RequestedAt = now, ExpiresAt = now.AddHours(24)
                });
                setup.Connectors.Add(new Connector
                {
                    Id = tenantAConnectorId, TenantId = tenantA.Id, Kind = "helpdesk", Name = "tenant-a-only connector",
                    BaseUrl = "https://tenant-a-only.example.test", AuthType = "none", IsEnabled = true, CreatedAt = now
                });
                setup.AuditEvents.Add(new AuditEvent
                {
                    Id = tenantAAuditId, TenantId = tenantA.Id, OccurredAt = now.AddMinutes(-1), ActorType = "User",
                    ActorId = "tenant-a-only-actor", Action = "tenant.a.marker", EntityType = "ticket",
                    EntityId = tenantATicketId.ToString(), CorrelationId = "tenant-a-only-audit-corr", Reason = "tenant-a-only reason",
                    Summary = JsonDocument.Parse("""{"marker":"tenant-a-only-audit-summary"}""")
                });
                await setup.SaveChangesAsync();
            }

            using (tenantScope.Begin(tenantB.Id))
            {
                tenantBAdmin = await setup.Users.SingleAsync(user => user.Role == "Admin");
            }
        }

        var tenantAIds = new Dictionary<string, Guid>(StringComparer.Ordinal)
        {
            ["/users/{id}"] = tenantAAdmin.Id,
            ["/agents/{id}"] = await GetSeededAgentIdAsync(dbOptions, tenantScope, tenantA.Id),
            ["/kb/articles/{id}"] = tenantAMarkerArticleId,
            ["/tickets/{id}"] = tenantATicketId,
            ["/executions/{id}"] = tenantAExecutionId,
            ["/approvals/{id}"] = tenantAApprovalId,
            ["/connectors/{id}"] = tenantAConnectorId,
            ["/admin/jobs/{id}"] = Guid.CreateVersion7()
        };
        var allTenantAIds = tenantAIds.Values.Append(tenantA.Id).Append(tenantAAuditId).ToArray();
        var before = await SnapshotTenantAsync(dbOptions, tenantScope, tenantA.Id);
        var beforeA = JsonDocument.Parse(before).RootElement.Clone();

        await using var host = await IsolationApiHost.StartAsync(postgres.GetConnectionString(), tenantA.Id, tenantB.Id);
        using var clientB = host.ClientFor(tenantBAdmin);
        using var clientA = host.ClientFor(tenantAAdmin);
        using var anonymous = host.AnonymousClient();

        using var openApi = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "triagent.v1.json")));
        var operations = openApi.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject()
                .Where(method => method.Name is "get" or "post" or "put" or "patch" or "delete")
                .Select(method => (Method: method.Name.ToUpperInvariant(), Path: path.Name)))
            .ToArray();
        operations.ShouldNotBeEmpty();
        var covered = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (method, template) in operations)
        {
            var operation = $"{method} {template}";
            if (template.Contains("{id}", StringComparison.Ordinal))
            {
                var requestPath = template.Replace("{id}", ResolveTenantAId(template, tenantAIds).ToString("D"), StringComparison.Ordinal);
                using var request = CreateForeignIdRequest(method, template, requestPath);
                using var response = await clientB.SendAsync(request);
                var responseBody = await response.Content.ReadAsStringAsync();
                response.StatusCode.ShouldBe(HttpStatusCode.NotFound,
                    $"Tenant B could access or mutate tenant A via {operation}. Response: {responseBody}");
                AssertNoTenantAData(responseBody, allTenantAIds, operation);
                covered.Add(operation);
                continue;
            }

            switch (operation)
            {
                case "GET /health/live":
                case "GET /health/ready":
                {
                    using var response = await anonymous.GetAsync(template);
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "POST /auth/login":
                {
                    using var response = await anonymous.PostAsJsonAsync("/auth/login",
                        new LoginRequest("admin@globex.test", IsolationApiHost.DemoPassword, "globex"));
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /auth/me":
                {
                    using var response = await clientB.GetAsync("/auth/me");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    body.ShouldContain("admin@globex.test");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /audit-events":
                {
                    using var response = await clientB.GetAsync($"/audit-events?EntityId={tenantATicketId:D}");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    using var document = JsonDocument.Parse(body);
                    document.RootElement.GetProperty("total").GetInt32().ShouldBe(0);
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /audit-events/export":
                {
                    using var response = await clientB.GetAsync("/audit-events/export?format=csv");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    response.Content.Headers.ContentType!.MediaType.ShouldBe("text/csv");
                    body.ShouldStartWith("id,occurredAt,actorType,actorId,action,entityType,entityId,correlationId,executionId,reason,inputHash,summary");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /tenants/current":
                {
                    using var response = await clientB.GetAsync("/tenants/current");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    body.ShouldContain("\"slug\":\"globex\"");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "PUT /tenants/current":
                {
                    using var response = await clientB.PutAsJsonAsync("/tenants/current",
                        new UpdateTenantRequest("Globex Renamed", new TenantSettings(AutoRunOnIntake: true, AutoSendCategories: [])));
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    body.ShouldContain("Globex Renamed");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /users":
                {
                    using var response = await clientB.GetAsync("/users");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    body.ShouldContain("admin@globex.test");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "POST /users":
                {
                    using var response = await clientB.PostAsJsonAsync("/users",
                        new CreateUserRequest("tenant-b-created@globex.test", "Tenant B Created", "Synthetic!Passw0rd123", "Viewer"));
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.Created, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /agents":
                {
                    using var response = await clientB.GetAsync("/agents");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "POST /agents":
                {
                    using var response = await clientB.PostAsJsonAsync("/agents",
                        new AgentRequest("Tenant B Created Agent", "Synthetic tenant B agent.", "Synthetic tenant B prompt.",
                            "HeuristicMock", 0.2m, ["helpdesk.add_internal_note"], false, true));
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.Created, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /kb/articles":
                {
                    using var response = await clientB.GetAsync("/kb/articles");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "POST /kb/articles":
                {
                    using var response = await clientB.PostAsJsonAsync("/kb/articles",
                        new KbArticleRequest("Tenant B created article", "Synthetic tenant B content.", ["tenant-b"]));
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.Created, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /kb/search":
                {
                    using var response = await clientB.GetAsync($"/kb/search?q={TenantAMarker}");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    using var document = JsonDocument.Parse(body);
                    document.RootElement.GetArrayLength().ShouldBe(0);
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /tickets":
                {
                    using var response = await clientB.GetAsync("/tickets");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "POST /tickets":
                {
                    using var response = await clientB.PostAsJsonAsync("/tickets",
                        new CreateTicketRequest("TENANT-B-CREATED-001", "Tenant B created ticket", "Synthetic tenant B body.",
                            "tenant-b-created@globex.test", null, null));
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.Created, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "POST /tickets/import":
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, "/tickets/import");
                    var content = new MultipartFormDataContent();
                    var bytes = Encoding.UTF8.GetBytes(
                        "{\"external_id\":\"TENANT-A-EXT-001\",\"subject\":\"Tenant B imported ticket\",\"body\":\"Synthetic tenant B import.\",\"customer_email\":\"tenant-b-import@globex.test\"}\n");
                    var file = new ByteArrayContent(bytes);
                    file.Headers.ContentType = new MediaTypeHeaderValue("application/x-ndjson");
                    content.Add(file, "file", "tickets.jsonl");
                    request.Content = content;
                    using var response = await clientB.SendAsync(request);
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    using var document = JsonDocument.Parse(body);
                    document.RootElement.GetProperty("imported").GetInt32().ShouldBe(1);
                    document.RootElement.GetProperty("skipped").GetInt32().ShouldBe(0);
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /tools":
                {
                    using var response = await clientB.GetAsync("/tools");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    body.ShouldNotContain("\"maxPerHour\":77");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "PUT /tool-policies/{toolName}":
                {
                    using var response = await clientB.PutAsJsonAsync("/tool-policies/billing.issue_refund",
                        new ToolPolicyRequest(true, null, 5));
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    body.ShouldContain("\"maxPerHour\":5");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /executions":
                {
                    using var response = await clientB.GetAsync("/executions");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /approvals":
                {
                    using var response = await clientB.GetAsync("/approvals");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "GET /connectors":
                {
                    using var response = await clientB.GetAsync("/connectors");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "POST /connectors":
                {
                    using var response = await clientB.PostAsJsonAsync("/connectors",
                        new ConnectorEndpoints.CreateConnectorRequest("helpdesk", "Tenant B created connector",
                            "https://tenant-b-connector.example.test", "none"));
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.Created, $"{operation} response: {body}");
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                case "POST /webhooks/tickets":
                {
                    var spoofPayload = "{\"externalId\":\"TENANT-A-WEBHOOK-SPOOF\",\"subject\":\"Synthetic spoof\",\"body\":\"Synthetic spoof body.\",\"customerEmail\":\"spoof@example.test\"}";
                    using var spoof = await SendSignedWebhookAsync(anonymous, spoofPayload, tenantA.Id, IsolationApiHost.WebhookSecretB);
                    (await spoof.Content.ReadAsStringAsync()).ShouldBeEmpty();
                    spoof.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

                    var validPayload = "{\"externalId\":\"TENANT-B-WEBHOOK-001\",\"subject\":\"Tenant B webhook ticket\",\"body\":\"Synthetic tenant B webhook body.\",\"customerEmail\":\"webhook@globex.test\"}";
                    using var valid = await SendSignedWebhookAsync(anonymous, validPayload, tenantB.Id, IsolationApiHost.WebhookSecretB);
                    var validBody = await valid.Content.ReadAsStringAsync();
                    valid.StatusCode.ShouldBe(HttpStatusCode.Accepted, $"{operation} response: {validBody}");
                    validBody.ShouldContain("TENANT-B-WEBHOOK-001");
                    AssertNoTenantAData(validBody, allTenantAIds, operation);
                    break;
                }
                case "GET /admin/jobs":
                {
                    using var response = await clientB.GetAsync("/admin/jobs?status=DeadLetter");
                    var body = await response.Content.ReadAsStringAsync();
                    response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{operation} response: {body}");
                    using var document = JsonDocument.Parse(body);
                    document.RootElement.GetProperty("total").GetInt32().ShouldBe(0);
                    AssertNoTenantAData(body, allTenantAIds, operation);
                    break;
                }
                default:
                    throw new InvalidOperationException($"Unhandled OpenAPI operation {operation}; add an isolation probe.");
            }

            covered.Add(operation);
        }

        var allOperations = operations.Select(item => $"{item.Method} {item.Path}").ToHashSet(StringComparer.Ordinal);
        covered.SetEquals(allOperations).ShouldBeTrue(
            $"SEC-001 must enumerate every OpenAPI operation. Missing: {string.Join(", ", allOperations.Except(covered).Order())}");

        // Extra filter probes: tenant A ids passed as query parameters must not surface tenant A rows.
        using (var executions = await clientB.GetAsync($"/executions?ticketId={tenantATicketId:D}"))
        {
            using var doc = JsonDocument.Parse(await executions.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("total").GetInt32().ShouldBe(0);
        }
        using (var tickets = await clientB.GetAsync($"/tickets?q={TenantAMarker}"))
        {
            using var doc = JsonDocument.Parse(await tickets.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("total").GetInt32().ShouldBe(0);
        }
        using (var filters = await clientB.GetAsync($"/audit-events?CorrelationId=tenant-a-only-audit-corr"))
        {
            using var doc = JsonDocument.Parse(await filters.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("total").GetInt32().ShouldBe(0);
        }

        // The only tenant-B webhook auto-run scheduler call must be enqueued for tenant B itself.
        host.Jobs.Enqueued.ShouldContain(job => job.TenantId == tenantB.Id && job.Type == DurableIntakeRunScheduler.RunExecutionJobType);
        host.Jobs.Enqueued.ShouldAllBe(job => job.TenantId == tenantB.Id);

        var after = await SnapshotTenantAsync(dbOptions, tenantScope, tenantA.Id);
        after.ShouldBe(before, "Tenant B probes must not mutate any tenant A row or audit event.");
        using (var beforeDocument = JsonDocument.Parse(before))
        using (var afterDocument = JsonDocument.Parse(after))
        {
            beforeDocument.RootElement.GetProperty("tenant").GetProperty("name").GetString().ShouldBe("Acme Retail");
            afterDocument.RootElement.GetProperty("tenant").GetProperty("name").GetString().ShouldBe("Acme Retail");
        }
        using (var snapshotDocument = JsonDocument.Parse(after))
        {
            snapshotDocument.RootElement.GetProperty("tickets").EnumerateArray().ShouldAllBe(ticket =>
                ticket.GetProperty("status").GetString() == "New");
        }

        await using (var verify = new TriagentDbContext(dbOptions, tenantContext))
        {
            using (tenantScope.Begin(tenantA.Id))
            {
                (await verify.Tickets.CountAsync()).ShouldBe(1);
                (await verify.Connectors.SingleAsync()).Name.ShouldBe("tenant-a-only connector");
                (await verify.KbArticles.AnyAsync(article => article.Id == tenantAMarkerArticleId)).ShouldBeTrue();
                var policy = await verify.ToolPolicies.SingleAsync(row => row.ToolName == "billing.issue_refund");
                policy.Enabled.ShouldBeFalse();
                policy.MaxPerHour.ShouldBe(77);
                var ticket = await verify.Tickets.SingleAsync();
                ticket.Subject.ShouldBe($"{TenantAMarker} tenant-a-only subject");
                (await verify.Approvals.SingleAsync()).Status.ShouldBe("Pending");
                (await verify.Executions.SingleAsync()).Status.ShouldBe("AwaitingApproval");
            }

            using (tenantScope.Begin(tenantB.Id))
            {
                var tenant = await verify.Tenants.SingleAsync(row => row.Id == tenantB.Id);
                tenant.Name.ShouldBe("Globex Renamed");
                (await verify.Users.AnyAsync(user => user.Email == "tenant-b-created@globex.test")).ShouldBeTrue();
                (await verify.Agents.AnyAsync(agent => agent.Name == "Tenant B Created Agent")).ShouldBeTrue();
                (await verify.KbArticles.AnyAsync(article => article.Title == "Tenant B created article")).ShouldBeTrue();
                (await verify.Connectors.AnyAsync(connector => connector.Name == "Tenant B created connector")).ShouldBeTrue();
                var policy = await verify.ToolPolicies.SingleAsync(row => row.ToolName == "billing.issue_refund");
                policy.MaxPerHour.ShouldBe(5);
                var imported = await verify.Tickets.SingleAsync(ticket => ticket.ExternalId == "TENANT-A-EXT-001");
                imported.Subject.ShouldBe("Tenant B imported ticket");
                imported.TenantId.ShouldBe(tenantB.Id);
                (await verify.Tickets.AnyAsync(ticket => ticket.ExternalId == "TENANT-B-WEBHOOK-001" && ticket.Source == "webhook")).ShouldBeTrue();
                (await verify.AuditEvents.CountAsync()).ShouldBeGreaterThan(0);
            }

            using (tenantScope.Begin(tenantA.Id))
            {
                (await verify.Tickets.AnyAsync(ticket => ticket.ExternalId == "TENANT-A-WEBHOOK-SPOOF")).ShouldBeFalse();
            }
        }

        // Sanity: tenant A itself can still read its own data.
        using (var ownTicket = await clientA.GetAsync($"/tickets/{tenantATicketId:D}"))
        {
            ownTicket.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await ownTicket.Content.ReadAsStringAsync()).ShouldContain(TenantAMarker);
        }
    }

    [Fact]
    public async Task Sec002_signalr_negotiate_auth_and_tenant_group_routing_are_isolated()
    {
        var tenantA = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var tenantB = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var userA = new AuthenticatedUser(tenantA, Guid.Parse("aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa"), "viewer@tenant-a.test", "Tenant A Viewer", "Viewer");
        var userB = new AuthenticatedUser(tenantB, Guid.Parse("bbbbbbbb-1111-4111-8111-bbbbbbbbbbbb"), "viewer@tenant-b.test", "Tenant B Viewer", "Viewer");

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
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            jwtSettings.Configure(options);
            options.Events = ExecutionHubAuthentication.PrependTo(options.Events);
        });
        builder.Services.AddTriagentAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRealtimeEndpoints();
        await app.StartAsync();
        using var anonymous = app.GetTestClient();
        var issuer = new DevJwtTokenIssuer(jwtSettings, TimeProvider.System);
        var tokenA = issuer.Issue(userA).AccessToken;
        var tokenB = issuer.Issue(userB).AccessToken;

        using (var unauthenticated = await anonymous.PostAsync("/hubs/executions/negotiate?negotiateVersion=1", null))
            unauthenticated.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        using (var clientA = app.GetTestClient())
        {
            clientA.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);
            using var negotiateA = await clientA.PostAsync("/hubs/executions/negotiate?negotiateVersion=1", null);
            negotiateA.StatusCode.ShouldBe(HttpStatusCode.OK);
            var bodyA = await negotiateA.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(bodyA);
            document.RootElement.GetProperty("connectionToken").GetString().ShouldNotBeNullOrWhiteSpace();
            bodyA.ShouldNotContain(tenantB.ToString("D"));
        }
        using (var clientB = app.GetTestClient())
        {
            clientB.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenB);
            using var negotiateB = await clientB.PostAsync($"/hubs/executions/negotiate?negotiateVersion=1&access_token={Uri.EscapeDataString(tokenB)}", null);
            // Access-token query is accepted on the hub path, but an explicit header is also present here.
            negotiateB.StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        using (var queryClient = app.GetTestClient())
        using (var queryNegotiate = await queryClient.PostAsync(
            $"/hubs/executions/negotiate?negotiateVersion=1&access_token={Uri.EscapeDataString(tokenB)}", null))
            queryNegotiate.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Each connection is placed only in the group derived from its own validated tid claim.
        var groups = new IsolationGroupManager();
        var hubA = new ExecutionHub
        {
            Context = new IsolationHubCallerContext(new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", tenantA.ToString("D"))], "test")), "conn-a"),
            Groups = groups
        };
        var hubB = new ExecutionHub
        {
            Context = new IsolationHubCallerContext(new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", tenantB.ToString("D"))], "test")), "conn-b"),
            Groups = groups
        };
        await hubA.OnConnectedAsync();
        await hubB.OnConnectedAsync();
        groups.Added.ShouldBe([
            ("conn-a", ExecutionEventGroups.Tenant(tenantA)),
            ("conn-b", ExecutionEventGroups.Tenant(tenantB))
        ]);
        ExecutionEventGroups.Tenant(tenantA).ShouldNotBe(ExecutionEventGroups.Tenant(tenantB));
        typeof(ExecutionHub).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.DeclaredOnly).Select(method => method.Name).ShouldBe(["OnConnectedAsync"]);

        // Relay -> SignalR publisher routes tenant A events only to tenant A's group.
        var hubContext = new IsolationHubContext();
        var publisher = new SignalRExecutionEventPublisher(hubContext);
        var relay = new ExecutionHubNotificationRelay(new ConfigurationBuilder().Build(), publisher, NullLogger<ExecutionHubNotificationRelay>.Instance);
        var executionA = Guid.Parse("aaaaaaaa-2222-4333-8444-555555555555");
        var approvalA = Guid.Parse("bbbbbbbb-2222-4333-8444-555555555555");
        var executionB = Guid.Parse("cccccccc-2222-4333-8444-555555555555");
        await relay.DispatchAsync(ExecutionEventMessage.ExecutionUpdated(tenantA, executionA, "Running", "None").ToJson());
        await relay.DispatchAsync(ExecutionEventMessage.ApprovalRequested(tenantA, approvalA, executionA, "billing.issue_refund").ToJson());
        await relay.DispatchAsync(ExecutionEventMessage.ExecutionUpdated(tenantB, executionB, "Running", "None").ToJson());

        hubContext.Sent.Count.ShouldBe(3);
        hubContext.Sent[0].Group.ShouldBe(ExecutionEventGroups.Tenant(tenantA));
        hubContext.Sent[0].Method.ShouldBe(ExecutionEventNames.ExecutionUpdated);
        hubContext.Sent[0].Payload.ShouldBe(new ExecutionUpdatedEvent(executionA, "Running", "None"));
        hubContext.Sent[1].Group.ShouldBe(ExecutionEventGroups.Tenant(tenantA));
        hubContext.Sent[1].Method.ShouldBe(ExecutionEventNames.ApprovalRequested);
        hubContext.Sent[1].Payload.ShouldBe(new ApprovalRequestedEvent(approvalA, executionA, "billing.issue_refund"));
        hubContext.Sent[2].Group.ShouldBe(ExecutionEventGroups.Tenant(tenantB));
        hubContext.Sent.Any(item => item.Group == ExecutionEventGroups.Tenant(tenantB) &&
            item.Payload is ExecutionUpdatedEvent updated && updated.ExecutionId == executionA).ShouldBeFalse();
        hubContext.Sent.Any(item => item.Group == ExecutionEventGroups.Tenant(tenantA) &&
            item.Payload is ExecutionUpdatedEvent updated && updated.ExecutionId == executionB).ShouldBeFalse();
    }

    [Fact]
    public async Task Sec003_job_queue_and_audit_export_are_tenant_scoped()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_tenant_isolation_sec003")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var tenantScope = new JobTenantScope();
        var tenantContext = new JobTenantContext(tenantScope);
        var dbOptions = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseNpgsql(connectionString)
            .AddInterceptors(new TenantSaveChangesInterceptor(tenantContext))
            .Options;
        var passwordHasher = new PasswordHasher<User>();
        var clock = new IsolationMutableTimeProvider(DateTimeOffset.UtcNow);
        Tenant tenantA;
        Tenant tenantB;
        User tenantAAdmin;
        User tenantBAdmin;
        User tenantBViewer;
        Guid executionA;
        Guid executionB;
        Guid approvalA;
        Guid approvalB;
        Guid auditEventA;
        Guid auditEventB;
        Guid importedTicketA;

        await using (var setup = new TriagentDbContext(dbOptions, tenantContext))
        {
            await setup.Database.MigrateAsync();
            await new DemoDataSeeder(setup, tenantScope, passwordHasher, clock).SeedAsync();
            tenantA = await setup.Tenants.SingleAsync(row => row.Slug == "acme-retail");
            tenantB = await setup.Tenants.SingleAsync(row => row.Slug == "globex");
            executionA = Guid.CreateVersion7();
            executionB = Guid.CreateVersion7();
            approvalA = Guid.CreateVersion7();
            approvalB = Guid.CreateVersion7();
            auditEventA = Guid.CreateVersion7();
            auditEventB = Guid.CreateVersion7();
            importedTicketA = Guid.CreateVersion7();
            var now = clock.GetUtcNow();

            using (tenantScope.Begin(tenantA.Id))
            {
                tenantAAdmin = await setup.Users.SingleAsync(user => user.Role == "Admin");
                setup.Tickets.Add(new Ticket
                {
                    Id = importedTicketA, Source = "manual", Subject = "Tenant A expiry ticket", Body = "Synthetic tenant A body.",
                    CustomerEmail = "tenant-a-expiry@acme-retail.test", Status = "AwaitingApproval", CreatedAt = now, UpdatedAt = now
                });
                setup.Executions.Add(new Execution
                {
                    Id = executionA, TenantId = tenantA.Id, TicketId = importedTicketA, Status = "AwaitingApproval", Outcome = "None",
                    CorrelationId = "corr-tenant-a-expiry", AgentConfigSnapshot = JsonDocument.Parse("{}"), CreatedAt = now
                });
                setup.Approvals.Add(new Approval
                {
                    Id = approvalA, TenantId = tenantA.Id, ExecutionId = executionA, ToolName = "billing.issue_refund",
                    ProposedArgs = JsonDocument.Parse("""{"order_id":"ord-a","amount":10,"currency":"USD","reason_code":"other"}"""),
                    ArgsHash = "hash-a", RiskLevel = "WriteHigh", Reason = "Tenant A due approval.", PolicyRuleIds = ["POL-050"],
                    Status = "Pending", RequestedAt = now.AddHours(-1), ExpiresAt = now.AddMinutes(-5)
                });
                setup.AuditEvents.Add(new AuditEvent
                {
                    Id = auditEventA, TenantId = tenantA.Id, OccurredAt = now.AddMinutes(-2), ActorType = "User",
                    ActorId = "tenant-a-actor", Action = "tenant.a.marker", EntityType = "ticket", EntityId = "tenant-a-entity-001",
                    CorrelationId = "tenant-a-audit-corr", Summary = JsonDocument.Parse("""{"marker":"tenant-a-only-audit"}""")
                });
                await setup.SaveChangesAsync();
            }

            using (tenantScope.Begin(tenantB.Id))
            {
                tenantBAdmin = await setup.Users.SingleAsync(user => user.Role == "Admin");
                tenantBViewer = await setup.Users.SingleAsync(user => user.Role == "Viewer");
                var ticketB = Guid.CreateVersion7();
                setup.Tickets.Add(new Ticket
                {
                    Id = ticketB, Source = "manual", Subject = "Tenant B expiry ticket", Body = "Synthetic tenant B body.",
                    CustomerEmail = "tenant-b-expiry@globex.test", Status = "AwaitingApproval", CreatedAt = now, UpdatedAt = now
                });
                setup.Executions.Add(new Execution
                {
                    Id = executionB, TenantId = tenantB.Id, TicketId = ticketB, Status = "AwaitingApproval", Outcome = "None",
                    CorrelationId = "corr-tenant-b-expiry", AgentConfigSnapshot = JsonDocument.Parse("{}"), CreatedAt = now
                });
                setup.Approvals.Add(new Approval
                {
                    Id = approvalB, TenantId = tenantB.Id, ExecutionId = executionB, ToolName = "billing.issue_refund",
                    ProposedArgs = JsonDocument.Parse("""{"order_id":"ord-b","amount":10,"currency":"USD","reason_code":"other"}"""),
                    ArgsHash = "hash-b", RiskLevel = "WriteHigh", Reason = "Tenant B due approval.", PolicyRuleIds = ["POL-050"],
                    Status = "Pending", RequestedAt = now.AddHours(-1), ExpiresAt = now.AddMinutes(-5)
                });
                setup.AuditEvents.Add(new AuditEvent
                {
                    Id = auditEventB, TenantId = tenantB.Id, OccurredAt = now.AddMinutes(-1), ActorType = "User",
                    ActorId = "tenant-b-actor", Action = "tenant.b.marker", EntityType = "ticket", EntityId = "tenant-b-entity-001",
                    CorrelationId = "tenant-b-audit-corr", Summary = JsonDocument.Parse("""{"marker":"tenant-b-only-audit"}""")
                });
                setup.AuditEvents.Add(new AuditEvent
                {
                    Id = Guid.CreateVersion7(), TenantId = tenantB.Id, OccurredAt = now.AddMinutes(-3), ActorType = "System",
                    ActorId = "=SUM(A1)", Action = "tenant.b.formula", EntityType = "ticket", EntityId = "tenant-b-entity-002",
                    CorrelationId = "tenant-b-audit-corr-2", Summary = JsonDocument.Parse("{}")
                });
                await setup.SaveChangesAsync();
            }
        }

        var auditIds = new[] { auditEventA, approvalA, executionA, importedTicketA };
        var markers = new[] { "tenant-a-only", "tenant.a.marker", "tenant-a-entity-001", "tenant-a-audit-corr", "tenant-a-actor" };

        await using (var host = await IsolationApiHost.StartAsync(connectionString, tenantA.Id, tenantB.Id))
        {
            using var clientA = host.ClientFor(tenantAAdmin);
            using var clientB = host.ClientFor(tenantBAdmin);
            using var viewerB = host.ClientFor(tenantBViewer);
            using var anonymous = host.AnonymousClient();

            using (var unauthExport = await anonymous.GetAsync("/audit-events/export?format=csv"))
                unauthExport.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

            using (var exportB = await clientB.GetAsync("/audit-events/export?format=csv"))
            {
                var body = await exportB.Content.ReadAsStringAsync();
                exportB.StatusCode.ShouldBe(HttpStatusCode.OK, body);
                exportB.Content.Headers.ContentType!.MediaType.ShouldBe("text/csv");
                exportB.Content.Headers.ContentDisposition?.FileName.ShouldBe("audit-events.csv");
                body.ShouldStartWith("id,occurredAt,actorType,actorId,action,entityType,entityId,correlationId,executionId,reason,inputHash,summary\r\n");
                body.ShouldContain("tenant.b.marker");
                body.ShouldContain("tenant-b-only-audit");
                body.ShouldContain("tenant-b-entity-001");
                body.ShouldContain("'=SUM(A1)");
                foreach (var marker in markers) body.ShouldNotContain(marker);
                foreach (var id in auditIds) body.ShouldNotContain(id.ToString("D"));
            }

            foreach (var filter in new[] { "EntityId=tenant-a-entity-001", "CorrelationId=tenant-a-audit-corr" })
            {
                using var filtered = await clientB.GetAsync($"/audit-events/export?format=csv&{filter}");
                var body = await filtered.Content.ReadAsStringAsync();
                filtered.StatusCode.ShouldBe(HttpStatusCode.OK, body);
                var lines = body.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                lines.Length.ShouldBe(1, $"Tenant B export with filter {filter} must only contain the CSV header.");
                lines[0].ShouldBe("id,occurredAt,actorType,actorId,action,entityType,entityId,correlationId,executionId,reason,inputHash,summary");
            }

            using (var exportA = await clientA.GetAsync("/audit-events/export?format=csv"))
            {
                var body = await exportA.Content.ReadAsStringAsync();
                exportA.StatusCode.ShouldBe(HttpStatusCode.OK, body);
                body.ShouldContain("tenant.a.marker");
                body.ShouldContain("tenant-a-only-audit");
                body.ShouldContain("tenant-a-entity-001");
                body.ShouldNotContain("tenant.b.marker");
                body.ShouldNotContain("tenant-b-only-audit");
                body.ShouldNotContain(auditEventB.ToString("D"));
            }

            using (var filteredA = await clientA.GetAsync("/audit-events/export?format=csv&CorrelationId=tenant-a-audit-corr"))
            {
                var body = await filteredA.Content.ReadAsStringAsync();
                filteredA.StatusCode.ShouldBe(HttpStatusCode.OK, body);
                body.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(2);
                body.ShouldContain("tenant.a.marker");
            }

            using (var viewerExport = await viewerB.GetAsync("/audit-events/export?format=csv&EntityId=tenant-b-entity-001"))
            {
                var body = await viewerExport.Content.ReadAsStringAsync();
                viewerExport.StatusCode.ShouldBe(HttpStatusCode.OK, body);
                body.ShouldContain("tenant.b.marker");
                foreach (var marker in markers) body.ShouldNotContain(marker);
            }

            foreach (var invalid in new[] { "format=json", "ActorType=Robot", "From=2026-12-25T10:00:00Z&To=2026-12-25T09:00:00Z", "CorrelationId=" + new string('c', 129) })
            {
                using var bad = await clientB.GetAsync($"/audit-events/export?format=csv&{invalid}".Replace("format=csv&format=json", "format=json", StringComparison.Ordinal));
                bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"Expected 400 for invalid export query {invalid}.");
            }

            using (var auditB = await clientB.GetAsync("/audit-events?EntityId=tenant-a-entity-001"))
            {
                using var document = JsonDocument.Parse(await auditB.Content.ReadAsStringAsync());
                auditB.StatusCode.ShouldBe(HttpStatusCode.OK);
                document.RootElement.GetProperty("total").GetInt32().ShouldBe(0);
            }
            using (var auditA = await clientA.GetAsync("/audit-events?EntityId=tenant-a-entity-001"))
            {
                using var document = JsonDocument.Parse(await auditA.Content.ReadAsStringAsync());
                auditA.StatusCode.ShouldBe(HttpStatusCode.OK);
                document.RootElement.GetProperty("total").GetInt32().ShouldBe(1);
            }
        }

        // Job queue + worker tenant scoping, backed by PostgreSQL.
        var orchestratorCalls = new IsolationOrchestratorCalls();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IRetryDelayProvider>(new IsolationFixedRetryDelayProvider());
        services.AddSingleton(orchestratorCalls);
        services.AddScoped<IJobTenantScope, JobTenantScope>();
        services.AddScoped<ITenantContext, WorkerTenantContext>();
        services.AddScoped<TenantSaveChangesInterceptor>();
        services.AddDbContext<TriagentDbContext>((provider, options) => options.UseNpgsql(connectionString)
            .AddInterceptors(provider.GetRequiredService<TenantSaveChangesInterceptor>()));
        services.AddScoped<IJobQueue, PostgresJobQueue>();
        services.AddScoped<IAuditLog, AuditLogService>();
        services.AddScoped<IExecutionOrchestrator, IsolationRecordingOrchestrator>();
        services.AddScoped<IJobHandler, ExpireApprovalsJobHandler>();
        services.AddScoped<IJobHandler, RunExecutionJobHandler>();
        services.AddScoped<IJobHandler, ResumeExecutionJobHandler>();
        services.AddScoped<IJobProcessor, JobProcessor>();
        await using var provider = services.BuildServiceProvider();

        async Task<JobLease> ClaimAsync()
        {
            await using var scope = provider.CreateAsyncScope();
            var lease = await scope.ServiceProvider.GetRequiredService<IJobQueue>()
                .ClaimNextAsync("isolation-worker", TimeSpan.FromMinutes(2));
            lease.ShouldNotBeNull();
            return lease;
        }

        async Task ProcessAsync(JobLease lease)
        {
            await using var scope = provider.CreateAsyncScope();
            var jobTenantScope = scope.ServiceProvider.GetRequiredService<IJobTenantScope>();
            using (jobTenantScope.Begin(lease.TenantId))
            {
                await scope.ServiceProvider.GetRequiredService<IJobProcessor>().ProcessAsync(lease, CancellationToken.None);
                var completed = await scope.ServiceProvider.GetRequiredService<IJobQueue>()
                    .CompleteAsync(lease.Id, "isolation-worker");
                completed.ShouldBeTrue();
            }
        }

        Guid expireJobA;
        await using (var scope = provider.CreateAsyncScope())
        {
            expireJobA = await scope.ServiceProvider.GetRequiredService<IJobQueue>()
                .EnqueueAsync(tenantA.Id, ExpireApprovalsJobHandler.Type, "{}", "corr-tenant-a-expiry-job");
        }
        var leaseExpireA = await ClaimAsync();
        leaseExpireA.Id.ShouldBe(expireJobA);
        leaseExpireA.TenantId.ShouldBe(tenantA.Id);
        leaseExpireA.Type.ShouldBe(ExpireApprovalsJobHandler.Type);
        await ProcessAsync(leaseExpireA);

        await using (var verify = new TriagentDbContext(dbOptions, tenantContext))
        {
            using (tenantScope.Begin(tenantA.Id))
            {
                var approval = await verify.Approvals.SingleAsync(row => row.Id == approvalA);
                approval.Status.ShouldBe("Expired");
                approval.DecidedAt.ShouldNotBeNull();
                approval.DecidedAt.Value.ShouldBe(clock.GetUtcNow(), TimeSpan.FromMilliseconds(1));
                var audits = await verify.AuditEvents.Where(row => row.Action == "approval.expired").ToArrayAsync();
                audits.ShouldHaveSingleItem().EntityId.ShouldBe(approvalA.ToString("D"));
                audits[0].ActorType.ShouldBe("System");
            }
            using (tenantScope.Begin(tenantB.Id))
            {
                (await verify.Approvals.SingleAsync(row => row.Id == approvalB)).Status.ShouldBe("Pending");
                (await verify.AuditEvents.CountAsync(row => row.Action == "approval.expired")).ShouldBe(0);
            }
        }

        // A forged lease whose tenant id does not match the worker scope must fail closed.
        await using (var scope = provider.CreateAsyncScope())
        {
            var jobTenantScope = scope.ServiceProvider.GetRequiredService<IJobTenantScope>();
            using (jobTenantScope.Begin(tenantA.Id))
            {
                var handler = scope.ServiceProvider.GetRequiredService<IEnumerable<IJobHandler>>()
                    .OfType<ExpireApprovalsJobHandler>().Single();
                var forged = new JobLease(Guid.NewGuid(), tenantB.Id, ExpireApprovalsJobHandler.Type, "{}", "corr-forged", 1, 5, clock.GetUtcNow());
                var error = await Should.ThrowAsync<InvalidOperationException>(() => handler.HandleAsync(forged, CancellationToken.None));
                error.Message.ShouldContain("tenant");
            }
        }

        var resumeLeaseA = await ClaimAsync();
        resumeLeaseA.TenantId.ShouldBe(tenantA.Id);
        resumeLeaseA.Type.ShouldBe(RunExecutionJobHandler.ResumeType);
        using (var payload = JsonDocument.Parse(resumeLeaseA.PayloadJson))
            payload.RootElement.GetProperty("executionId").GetGuid().ShouldBe(executionA);
        await ProcessAsync(resumeLeaseA);

        Guid expireJobB;
        await using (var scope = provider.CreateAsyncScope())
        {
            expireJobB = await scope.ServiceProvider.GetRequiredService<IJobQueue>()
                .EnqueueAsync(tenantB.Id, ExpireApprovalsJobHandler.Type, "{}", "corr-tenant-b-expiry-job");
        }
        var leaseExpireB = await ClaimAsync();
        leaseExpireB.Id.ShouldBe(expireJobB);
        leaseExpireB.TenantId.ShouldBe(tenantB.Id);
        await ProcessAsync(leaseExpireB);

        await using (var verify = new TriagentDbContext(dbOptions, tenantContext))
        {
            using (tenantScope.Begin(tenantB.Id))
            {
                var approval = await verify.Approvals.SingleAsync(row => row.Id == approvalB);
                approval.Status.ShouldBe("Expired");
                var audits = await verify.AuditEvents.Where(row => row.Action == "approval.expired").ToArrayAsync();
                audits.ShouldHaveSingleItem().EntityId.ShouldBe(approvalB.ToString("D"));
            }
            using (tenantScope.Begin(tenantA.Id))
            {
                (await verify.AuditEvents.CountAsync(row => row.Action == "approval.expired")).ShouldBe(1);
            }
        }

        var resumeLeaseB = await ClaimAsync();
        resumeLeaseB.TenantId.ShouldBe(tenantB.Id);
        resumeLeaseB.Type.ShouldBe(RunExecutionJobHandler.ResumeType);
        using (var payload = JsonDocument.Parse(resumeLeaseB.PayloadJson))
            payload.RootElement.GetProperty("executionId").GetGuid().ShouldBe(executionB);
        await ProcessAsync(resumeLeaseB);

        orchestratorCalls.Calls.ShouldBe([
            ("ResumeAsync", executionA, (Guid?)tenantA.Id),
            ("ResumeAsync", executionB, (Guid?)tenantB.Id)
        ]);

        // Expiry audit writes stay inside each tenant and never leak into another tenant's export.
        await using (var host = await IsolationApiHost.StartAsync(connectionString, tenantA.Id, tenantB.Id))
        {
            using var clientB = host.ClientFor(tenantBAdmin);
            using var exportB = await clientB.GetAsync("/audit-events/export?format=csv");
            var body = await exportB.Content.ReadAsStringAsync();
            exportB.StatusCode.ShouldBe(HttpStatusCode.OK, body);
            body.ShouldContain("approval.expired");
            body.ShouldContain(approvalB.ToString("D"));
            body.ShouldNotContain(approvalA.ToString("D"));
            foreach (var marker in markers) body.ShouldNotContain(marker);
        }
    }

    private static async Task<Guid> GetSeededAgentIdAsync(DbContextOptions<TriagentDbContext> dbOptions, IJobTenantScope tenantScope, Guid tenantId)
    {
        await using var db = new TriagentDbContext(dbOptions, new JobTenantContext(tenantScope));
        using (tenantScope.Begin(tenantId))
            return await db.Agents.Select(agent => agent.Id).SingleAsync();
    }

    private static async Task<string> SnapshotTenantAsync(DbContextOptions<TriagentDbContext> dbOptions, IJobTenantScope tenantScope, Guid tenantId)
    {
        await using var db = new TriagentDbContext(dbOptions, new JobTenantContext(tenantScope));
        using (tenantScope.Begin(tenantId))
        {
            var data = new
            {
                Tenant = await db.Tenants.AsNoTracking().SingleAsync(row => row.Id == tenantId),
                Users = await db.Users.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
                Agents = await db.Agents.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
                Articles = await db.KbArticles.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
                Tickets = await db.Tickets.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
                Executions = await db.Executions.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
                Approvals = await db.Approvals.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
                Connectors = await db.Connectors.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
                ToolPolicies = await db.ToolPolicies.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync(),
                AuditEvents = await db.AuditEvents.AsNoTracking().OrderBy(row => row.Id).ToArrayAsync()
            };
            return JsonSerializer.Serialize(data, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
    }

    private static Guid ResolveTenantAId(string template, IReadOnlyDictionary<string, Guid> tenantAIds)
    {
        foreach (var (prefix, id) in tenantAIds)
        {
            if (string.Equals(template, prefix, StringComparison.Ordinal) ||
                template.StartsWith(prefix + "/", StringComparison.Ordinal))
                return id;
        }
        throw new InvalidOperationException($"No tenant A fixture id is mapped for route template {template}.");
    }

    private static HttpRequestMessage CreateForeignIdRequest(string method, string template, string requestPath)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), requestPath);
        object? body = (method, template) switch
        {
            ("PATCH", "/users/{id}") => new UpdateUserRequest("Tenant B attempted edit", "Admin", false),
            ("PUT", "/agents/{id}") => new AgentRequest("Tenant B attempted edit", "Synthetic", "Synthetic system prompt.",
                "HeuristicMock", 0.2m, ["helpdesk.add_internal_note"], false, true),
            ("PUT", "/kb/articles/{id}") => new KbArticleRequest("Tenant B attempted edit", "Synthetic content only.", ["isolation-test"]),
            ("PUT", "/connectors/{id}") => new ConnectorEndpoints.UpdateConnectorRequest("Tenant B attempted edit",
                "https://tenant-b-update.example.test", "none"),
            ("POST", "/approvals/{id}/approve") => new ApproveApprovalRequest("tenant-b-attempt"),
            ("POST", "/approvals/{id}/reject") => new RejectApprovalRequest("tenant-b-attempt"),
            ("POST", "/tickets/{id}/run") => new RunTicketRequest(null),
            _ => null
        };
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private static void AssertNoTenantAData(string body, IEnumerable<Guid> tenantAIds, string operation)
    {
        foreach (var marker in TenantAMarkers)
            body.Contains(marker, StringComparison.OrdinalIgnoreCase)
                .ShouldBeFalse($"Tenant A marker '{marker}' appeared in response from {operation}.");
        foreach (var id in tenantAIds)
            body.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase)
                .ShouldBeFalse($"Tenant A id {id:D} appeared in response from {operation}.");
    }

    private static async Task<HttpResponseMessage> SendSignedWebhookAsync(HttpClient client, string payload, Guid tenantId, string secret)
    {
        var timestamp = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds();
        var bodyBytes = Encoding.UTF8.GetBytes(payload);
        var signed = Encoding.UTF8.GetBytes($"{timestamp}.").Concat(bodyBytes).ToArray();
        var signature = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed)).ToLowerInvariant();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/tickets");
        request.Headers.Add("X-Tenant-Id", tenantId.ToString("D"));
        request.Headers.Add("X-Timestamp", timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add("X-Signature", signature);
        request.Content = new ByteArrayContent(bodyBytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return await client.SendAsync(request);
    }

    private sealed class JobTenantContext(IJobTenantScope scope) : ITenantContext
    {
        public Guid? TenantId => scope.TenantId;
    }
}

internal sealed class IsolationApiHost : IAsyncDisposable
{
    public const string WebhookSecretA = "synthetic-tenant-a-webhook-secret-0123456789abcdef";
    public const string WebhookSecretB = "synthetic-tenant-b-webhook-secret-fedcba9876543210";
    public const string DemoPassword = "Demo!12345";

    private readonly WebApplication _app;

    private IsolationApiHost(WebApplication app, JwtAuthSettings jwtSettings, IsolationRecordingJobQueue jobs)
    {
        _app = app;
        JwtSettings = jwtSettings;
        Jobs = jobs;
    }

    public JwtAuthSettings JwtSettings { get; }
    public IsolationRecordingJobQueue Jobs { get; }

    public static async Task<IsolationApiHost> StartAsync(string connectionString, Guid tenantAId, Guid tenantBId)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Environment.EnvironmentName = Environments.Development;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Issuer"] = "https://triagent.tests",
            ["Auth:Jwt:Audience"] = "triagent-api-tests",
            ["Auth:Jwt:SigningKey"] = "synthetic-test-signing-key-at-least-32-bytes-long-00000000",
            [$"Webhooks:TenantSecrets:{tenantAId:D}"] = WebhookSecretA,
            [$"Webhooks:TenantSecrets:{tenantBId:D}"] = WebhookSecretB
        });
        var jwtSettings = JwtAuthSettings.FromConfiguration(builder.Configuration, builder.Environment);
        var jobs = new IsolationRecordingJobQueue();
        builder.Services.AddSingleton(jwtSettings);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<DevJwtTokenIssuer>();
        builder.Services.AddSignalR();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IJobTenantScope, JobTenantScope>();
        builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
        builder.Services.AddScoped<TenantSaveChangesInterceptor>();
        builder.Services.AddDbContext<TriagentDbContext>((services, options) => options.UseNpgsql(connectionString)
            .AddInterceptors(services.GetRequiredService<TenantSaveChangesInterceptor>()));
        builder.Services.AddScoped<IAuditLog, AuditLogService>();
        builder.Services.AddScoped<IKnowledgeBaseSearch, PostgresKnowledgeBaseSearch>();
        builder.Services.AddSingleton<IExecutionEventPublisher>(NoOpExecutionEventPublisher.Instance);
        builder.Services.AddScoped<IExecutionPreparer, ExecutionPreparer>();
        builder.Services.AddSingleton<IJobQueue>(jobs);
        builder.Services.AddScoped<IIntakeRunScheduler, DurableIntakeRunScheduler>();
        builder.Services.AddSingleton<IConnectorCredentialProtector>(_ => new AesGcmConnectorCredentialProtector(Convert.ToBase64String(new byte[32])));
        builder.Services.AddSingleton<IConnectorDnsResolver>(_ => new IsolationPublicDnsResolver());
        builder.Services.AddSingleton<ConnectorAddressGuard>();
        builder.Services.AddSingleton<IConnectorFactory, IsolationFakeConnectorFactory>();
        var passwordHasher = new PasswordHasher<User>();
        builder.Services.AddSingleton<IPasswordHasher<User>>(passwordHasher);
        builder.Services.AddSingleton(passwordHasher.HashPassword(new User(), "synthetic-isolation-test-dummy-password"));
        builder.Services.AddScoped<AuthenticationUserStore>();
        builder.Services.AddValidatorsFromAssemblyContaining<LoginRequestValidator>();
        builder.Services.AddScoped(typeof(ValidationEndpointFilter<>));
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            jwtSettings.Configure(options);
            options.Events = ExecutionHubAuthentication.PrependTo(options.Events);
        });
        builder.Services.AddTriagentAuthorization();
        builder.Services.AddRateLimiter(options => options.AddPolicy("login", _ => RateLimitPartition.GetNoLimiter("isolation-test")));
        var app = builder.Build();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapTriagentEndpoints();
        await app.StartAsync();
        return new IsolationApiHost(app, jwtSettings, jobs);
    }

    public HttpClient ClientFor(User user, string? role = null)
    {
        var token = new DevJwtTokenIssuer(JwtSettings, TimeProvider.System).Issue(new AuthenticatedUser(
            user.TenantId, user.Id, user.Email, user.DisplayName, role ?? user.Role));
        var client = _app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return client;
    }

    public HttpClient AnonymousClient() => _app.GetTestClient();

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

internal sealed class IsolationRecordingJobQueue : IJobQueue
{
    public List<(Guid TenantId, string Type, string PayloadJson, string CorrelationId)> Enqueued { get; } = [];

    public Task<Guid> EnqueueAsync(Guid tenantId, string type, string payloadJson, string correlationId,
        int maxAttempts = 5, CancellationToken cancellationToken = default)
    {
        Enqueued.Add((tenantId, type, payloadJson, correlationId));
        return Task.FromResult(Guid.NewGuid());
    }

    public Task<JobLease?> ClaimNextAsync(string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The isolation API host records jobs only.");

    public Task<bool> HeartbeatAsync(Guid jobId, string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The isolation API host records jobs only.");

    public Task<bool> CompleteAsync(Guid jobId, string workerId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The isolation API host records jobs only.");

    public Task<JobFailureResult?> FailAsync(Guid jobId, string workerId, string safeErrorCode, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The isolation API host records jobs only.");

    public Task<JobPage> ListAsync(Guid tenantId, string? status, int page, int pageSize, CancellationToken cancellationToken = default) =>
        Task.FromResult(new JobPage([], 0, page, pageSize));

    public Task<JobReplayResult> ReplayAsync(Guid tenantId, Guid jobId, CancellationToken cancellationToken = default) =>
        Task.FromResult(JobReplayResult.NotFound());

    public Task<bool> AttachExecutionAsync(Guid jobId, Guid tenantId, Guid executionId, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);
}

internal sealed class IsolationPublicDnsResolver : IConnectorDnsResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
        Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") });
}

internal sealed class IsolationFakeConnectorFactory : IConnectorFactory
{
    public IConnector Create(string name) => throw new NotSupportedException("Connector calls are not expected for cross-tenant probes.");

    public IConnector Create(string name, Uri baseAddress, TimeSpan timeout, bool allowPrivateNetworks = false, int maxRetries = 0) =>
        throw new NotSupportedException("Connector calls are not expected for cross-tenant probes.");
}

internal sealed class IsolationMutableTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan duration) => _now += duration;
}

internal sealed class IsolationFixedRetryDelayProvider : IRetryDelayProvider
{
    public TimeSpan GetDelay(int failedAttempt) => TimeSpan.FromSeconds(5);
}

internal sealed class IsolationOrchestratorCalls
{
    public List<(string Method, Guid Id, Guid? TenantId)> Calls { get; } = [];
}

internal sealed class IsolationRecordingOrchestrator(ITenantContext tenantContext, IsolationOrchestratorCalls calls) : IExecutionOrchestrator
{
    public Task<ExecutionRunResult> PrepareAsync(Guid ticketId, string? correlationId = null, Guid? initiatedByUserId = null,
        Guid? agentId = null, CancellationToken cancellationToken = default)
    {
        calls.Calls.Add(("PrepareAsync", ticketId, tenantContext.TenantId));
        return Task.FromResult(Result(ticketId, ticketId));
    }

    public Task<ExecutionRunResult> StartAsync(Guid ticketId, string? correlationId = null, Guid? initiatedByUserId = null,
        CancellationToken cancellationToken = default)
    {
        calls.Calls.Add(("StartAsync", ticketId, tenantContext.TenantId));
        return Task.FromResult(Result(ticketId, ticketId));
    }

    public Task<ExecutionRunResult> RunAsync(Guid executionId, CancellationToken cancellationToken = default)
    {
        calls.Calls.Add(("RunAsync", executionId, tenantContext.TenantId));
        return Task.FromResult(Result(executionId, Guid.Empty));
    }

    public Task<ExecutionRunResult> ResumeAsync(Guid executionId, CancellationToken cancellationToken = default)
    {
        calls.Calls.Add(("ResumeAsync", executionId, tenantContext.TenantId));
        return Task.FromResult(Result(executionId, Guid.Empty));
    }

    public Task<ExecutionRunResult?> FindByTicketAsync(Guid ticketId, string correlationId, CancellationToken cancellationToken = default) =>
        Task.FromResult<ExecutionRunResult?>(null);

    public Task<ExecutionRunResult> ReplayAsync(Guid executionId, CancellationToken cancellationToken = default)
    {
        calls.Calls.Add(("ReplayAsync", executionId, tenantContext.TenantId));
        return Task.FromResult(Result(executionId, Guid.Empty));
    }

    private static ExecutionRunResult Result(Guid executionId, Guid ticketId) =>
        new(executionId, ticketId, ExecutionStatuses.Succeeded, ExecutionOutcomes.Resolved, false);
}

internal sealed class IsolationGroupManager : IGroupManager
{
    public List<(string ConnectionId, string Group)> Added { get; } = [];

    public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
    {
        Added.Add((connectionId, groupName));
        return Task.CompletedTask;
    }

    public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

internal sealed class IsolationHubCallerContext(ClaimsPrincipal user, string connectionId) : HubCallerContext
{
    public override string ConnectionId { get; } = connectionId;
    public override ClaimsPrincipal User { get; } = user;
    public override string? UserIdentifier => null;
    public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
    public override IFeatureCollection Features { get; } = new FeatureCollection();
    public override CancellationToken ConnectionAborted { get; } = CancellationToken.None;
    public override void Abort() { }
}

internal sealed record IsolationHubSend(string Group, string Method, object? Payload);

internal sealed class IsolationHubContext : IHubContext<ExecutionHub>
{
    public IsolationHubClients Clients { get; } = new();
    public List<IsolationHubSend> Sent => Clients.Sent;
    IHubClients IHubContext<ExecutionHub>.Clients => Clients;
    public IGroupManager Groups => throw new NotSupportedException();
}

internal sealed class IsolationHubClients : IHubClients
{
    public List<IsolationHubSend> Sent { get; } = [];
    public IClientProxy All => throw new NotSupportedException();
    public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
    public IClientProxy Client(string connectionId) => throw new NotSupportedException();
    public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
    public IClientProxy Group(string groupName) => new IsolationClientProxy(groupName, Sent);
    public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
    public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
    public IClientProxy User(string userId) => throw new NotSupportedException();
    public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
}

internal sealed class IsolationClientProxy(string group, List<IsolationHubSend> sent) : IClientProxy
{
    public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
    {
        sent.Add(new IsolationHubSend(group, method, args.SingleOrDefault()));
        return Task.CompletedTask;
    }
}
