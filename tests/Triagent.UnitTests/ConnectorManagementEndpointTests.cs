using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Encodings.Web;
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
using Triagent.Application.Connectors;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ConnectorManagementEndpointTests
{
    private static readonly Guid TenantId = Guid.Parse("cb912fb7-902e-4ab8-8db8-7b44584b4e7a");

    [Fact]
    public async Task Connector_crud_is_tenant_scoped_encrypted_and_write_only_and_test_updates_health()
    {
        var key = Convert.ToBase64String(new byte[32]);
        var protector = new AesGcmConnectorCredentialProtector(key);
        var audit = new RecordingAuditLog();
        var databaseName = Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<TriagentDbContext>(options => options.UseInMemoryDatabase(databaseName));
        builder.Services.AddSingleton<ITenantContext>(new FixedTenantContext(TenantId));
        builder.Services.RemoveAll<TriagentDbContext>();
        builder.Services.AddScoped<TriagentDbContext>(services => new ConnectorTestDbContext(
            services.GetRequiredService<DbContextOptions<TriagentDbContext>>(), services.GetRequiredService<ITenantContext>()));
        builder.Services.AddSingleton<IAuditLog>(audit);
        builder.Services.AddSingleton<IConnectorCredentialProtector>(protector);
        builder.Services.AddSingleton<IConnectorDnsResolver, PublicResolver>();
        builder.Services.AddSingleton<ConnectorAddressGuard>();
        builder.Services.AddSingleton<IConnectorFactory, HealthyConnectorFactory>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddTriagentAuthorization();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, AdminAuthenticationHandler>("test", _ => { });
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapConnectorEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
            db.Connectors.Add(new Connector { Id = Guid.NewGuid(), TenantId = Guid.Parse("06a54220-573e-4db6-9bde-50201c1322ef"), Kind = "crm", Name = "Foreign", BaseUrl = "https://crm.example.test", AuthType = "none" });
            await db.SaveChangesAsync();
        }

        var created = await client.PostAsJsonAsync("/connectors", new { kind = "billing", name = "Demo Billing", baseUrl = "https://billing.example.test", authType = "api_key", credentials = "CANARY-SECRET-connector-write-only" });
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var responseJson = await created.Content.ReadAsStringAsync();
        responseJson.ShouldNotContain("CANARY-SECRET");
        var response = JsonSerializer.Deserialize<ConnectorEndpoints.ConnectorResponse>(responseJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var listed = await client.GetFromJsonAsync<ConnectorEndpoints.ConnectorResponse[]>("/connectors");
        listed!.Length.ShouldBe(1);
        listed[0].Id.ShouldBe(response.Id);

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
            var stored = await db.Connectors.IgnoreQueryFilters().SingleAsync(row => row.Id == response.Id);
            stored.TenantId.ShouldBe(TenantId);
            stored.EncryptedCredentials.ShouldNotBeNull();
            protector.Unprotect(stored.EncryptedCredentials, ConnectorCredentialContext.For(TenantId, response.Id)).ShouldBe("CANARY-SECRET-connector-write-only");
        }

        var updated = await client.PutAsJsonAsync($"/connectors/{response.Id}", new { name = "Updated Billing", baseUrl = "https://billing.example.test", authType = "api_key" });
        updated.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await updated.Content.ReadFromJsonAsync<ConnectorEndpoints.ConnectorResponse>())!.Name.ShouldBe("Updated Billing");
        var tested = await client.PostAsync($"/connectors/{response.Id}/test", null);
        tested.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await tested.Content.ReadFromJsonAsync<ConnectorEndpoints.ConnectorResponse>())!.LastHealthStatus.ShouldBe("healthy");
        (await client.DeleteAsync($"/connectors/{response.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetFromJsonAsync<ConnectorEndpoints.ConnectorResponse[]>("/connectors"))!.ShouldBeEmpty();
        audit.Actions.ShouldContain("connector.created");
        audit.Actions.ShouldContain("connector.updated");
        audit.Actions.ShouldContain("connector.tested");
        audit.Actions.ShouldContain("connector.deleted");
        protector.Dispose();
    }

    private sealed class FixedTenantContext(Guid id) : ITenantContext { public Guid? TenantId => id; }
    private sealed class ConnectorTestDbContext : TriagentDbContext
    {
        private readonly ITenantContext tenant;

        public ConnectorTestDbContext(DbContextOptions<TriagentDbContext> options, ITenantContext tenant) : base(options, tenant)
        {
            this.tenant = tenant;
        }

        private Guid? CurrentTestTenantId => tenant.TenantId;
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Ignore<Tenant>();
            modelBuilder.Ignore<User>();
            modelBuilder.Ignore<ToolPolicy>();
            modelBuilder.Ignore<Agent>();
            modelBuilder.Ignore<KbArticle>();
            modelBuilder.Ignore<Ticket>();
            modelBuilder.Ignore<Execution>();
            modelBuilder.Ignore<ExecutionStep>();
            modelBuilder.Ignore<Approval>();
            modelBuilder.Ignore<AuditEvent>();
            modelBuilder.Ignore<IdempotencyRecord>();
            modelBuilder.Ignore<JobQueueItem>();
            modelBuilder.Ignore<LlmCall>();
            modelBuilder.Entity<Connector>().HasKey(row => row.Id);
            modelBuilder.Entity<Connector>().HasQueryFilter(row => row.TenantId == CurrentTestTenantId);
        }
    }
    private sealed class PublicResolver : IConnectorDnsResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") });
    }
    private sealed class HealthyConnectorFactory : IConnectorFactory
    {
        public IConnector Create(string name) => throw new NotSupportedException();
        public IConnector Create(string name, Uri baseAddress, TimeSpan timeout, bool allowPrivateNetworks = false, int maxRetries = 0) => new HealthyConnector(name);
    }
    private sealed class HealthyConnector(string name) : IConnector
    {
        public string Name => name;
        public Task<HttpResponseMessage> SendAsync(ConnectorRequest request, CancellationToken cancellationToken = default) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        public void Dispose() { }
    }
    private sealed class RecordingAuditLog : IAuditLog
    {
        public List<string> Actions { get; } = [];
        public void Write(AuditWriteRequest entry) => Actions.Add(entry.Action);
        public Task<AuditEventPage> ReadAsync(AuditEventFilter filter, CancellationToken cancellationToken = default) => Task.FromResult(new AuditEventPage([], 0, filter.Page, filter.PageSize));
    }
    private sealed class AdminAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Role, "Admin"), new Claim("sub", "user-a")], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
