using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentValidation;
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
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class TenantSettingsEndpointTests
{
    private static readonly Guid TenantId = Guid.Parse("2f4c6c1e-7e0d-4d61-9c47-8f0f5f1a2b3c");

    [Fact]
    public async Task Viewer_reads_typed_settings_from_stored_snake_case_json()
    {
        await using var app = await CreateAppAsync();
        await SeedTenantAsync(app, """
            {"auto_run_on_intake":false,"auto_send_replies":false,"auto_send_categories":["order_status"],
             "classify_confidence_min":0.7,"auto_send_confidence_min":0.9,"four_eyes_required":true,
             "approval_ttl_hours":12,"refund_max_amount":150.5,"credit_max_amount":40,"refund_velocity_max_24h":2}
            """);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "Viewer");

        var response = await client.GetAsync("/tenants/current");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        root.GetProperty("id").GetGuid().ShouldBe(TenantId);
        root.GetProperty("name").GetString().ShouldBe("Synthetic Tenant");
        root.GetProperty("slug").GetString().ShouldBe("synthetic");
        var settings = root.GetProperty("settings");
        settings.GetProperty("autoRunOnIntake").GetBoolean().ShouldBeFalse();
        settings.GetProperty("autoSendReplies").GetBoolean().ShouldBeFalse();
        settings.GetProperty("autoSendCategories").EnumerateArray().Select(item => item.GetString()).ShouldBe(["order_status"]);
        settings.GetProperty("classifyConfidenceMin").GetDecimal().ShouldBe(0.7m);
        settings.GetProperty("autoSendConfidenceMin").GetDecimal().ShouldBe(0.9m);
        settings.GetProperty("fourEyesRequired").GetBoolean().ShouldBeTrue();
        settings.GetProperty("approvalTtlHours").GetInt32().ShouldBe(12);
        settings.GetProperty("refundMaxAmount").GetDecimal().ShouldBe(150.5m);
        settings.GetProperty("creditMaxAmount").GetDecimal().ShouldBe(40m);
        settings.GetProperty("refundVelocityMax24H").GetInt32().ShouldBe(2);
        settings.TryGetProperty("approval_ttl_hours", out _).ShouldBeFalse();
        root.TryGetProperty("settings", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Stored_settings_with_missing_or_malformed_keys_fall_back_to_safe_defaults()
    {
        await using var app = await CreateAppAsync();
        await SeedTenantAsync(app, """{"auto_send_replies":true,"approval_ttl_hours":"not-a-number"}""");
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "Viewer");

        var response = await client.GetAsync("/tenants/current");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<TenantResponse>();
        body.ShouldNotBeNull();
        body.Settings.AutoRunOnIntake.ShouldBeFalse();
        body.Settings.AutoSendReplies.ShouldBeTrue();
        body.Settings.AutoSendCategories.ShouldBe([]);
        body.Settings.ClassifyConfidenceMin.ShouldBe(0.6m);
        body.Settings.AutoSendConfidenceMin.ShouldBe(0.85m);
        body.Settings.FourEyesRequired.ShouldBeTrue();
        body.Settings.ApprovalTtlHours.ShouldBe(24);
        body.Settings.RefundMaxAmount.ShouldBe(200m);
        body.Settings.CreditMaxAmount.ShouldBe(50m);
        body.Settings.RefundVelocityMax24H.ShouldBe(3);
    }

    [Fact]
    public async Task Admin_updates_settings_persisting_snake_case_json_and_writing_an_audit_event()
    {
        var audit = new RecordingAuditLog();
        await using var app = await CreateAppAsync(audit);
        await SeedTenantAsync(app, "{}");
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
        client.DefaultRequestHeaders.Add("X-Test-Sub", "admin-1");
        var request = new UpdateTenantRequest("Renamed Tenant", new TenantSettings(
            AutoRunOnIntake: true,
            AutoSendReplies: true,
            AutoSendCategories: ["order_status", "billing_refund"],
            ClassifyConfidenceMin: 0.75m,
            AutoSendConfidenceMin: 0.92m,
            FourEyesRequired: false,
            ApprovalTtlHours: 48,
            RefundMaxAmount: 300m,
            CreditMaxAmount: 75m,
            RefundVelocityMax24H: 5));

        var response = await client.PutAsJsonAsync("/tenants/current", request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<TenantResponse>();
        body.ShouldNotBeNull();
        body.Id.ShouldBe(TenantId);
        body.Name.ShouldBe("Renamed Tenant");
        body.Slug.ShouldBe("synthetic");
        body.Settings.AutoRunOnIntake.ShouldBeTrue();
        body.Settings.AutoSendReplies.ShouldBeTrue();
        body.Settings.AutoSendCategories.ShouldBe(["order_status", "billing_refund"]);
        body.Settings.ClassifyConfidenceMin.ShouldBe(0.75m);
        body.Settings.AutoSendConfidenceMin.ShouldBe(0.92m);
        body.Settings.FourEyesRequired.ShouldBeFalse();
        body.Settings.ApprovalTtlHours.ShouldBe(48);
        body.Settings.RefundMaxAmount.ShouldBe(300m);
        body.Settings.CreditMaxAmount.ShouldBe(75m);
        body.Settings.RefundVelocityMax24H.ShouldBe(5);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(row => row.Id == TenantId);
        tenant.Name.ShouldBe("Renamed Tenant");
        tenant.Settings.RootElement.GetProperty("auto_run_on_intake").GetBoolean().ShouldBeTrue();
        tenant.Settings.RootElement.GetProperty("auto_send_replies").GetBoolean().ShouldBeTrue();
        tenant.Settings.RootElement.GetProperty("auto_send_categories").EnumerateArray().Select(item => item.GetString())
            .ShouldBe(["order_status", "billing_refund"]);
        tenant.Settings.RootElement.GetProperty("classify_confidence_min").GetDecimal().ShouldBe(0.75m);
        tenant.Settings.RootElement.GetProperty("auto_send_confidence_min").GetDecimal().ShouldBe(0.92m);
        tenant.Settings.RootElement.GetProperty("four_eyes_required").GetBoolean().ShouldBeFalse();
        tenant.Settings.RootElement.GetProperty("approval_ttl_hours").GetInt32().ShouldBe(48);
        tenant.Settings.RootElement.GetProperty("refund_max_amount").GetDecimal().ShouldBe(300m);
        tenant.Settings.RootElement.GetProperty("credit_max_amount").GetDecimal().ShouldBe(75m);
        tenant.Settings.RootElement.GetProperty("refund_velocity_max_24h").GetInt32().ShouldBe(5);
        tenant.Settings.RootElement.TryGetProperty("autoSendReplies", out _).ShouldBeFalse();

        var entry = audit.Entries.ShouldHaveSingleItem();
        entry.Action.ShouldBe("tenant.updated");
        entry.EntityType.ShouldBe("tenant");
        entry.EntityId.ShouldBe(TenantId.ToString());
        entry.ActorId.ShouldBe("admin-1");
        entry.Summary!.Value.GetProperty("changed").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Operator_cannot_update_tenant_settings()
    {
        var audit = new RecordingAuditLog();
        await using var app = await CreateAppAsync(audit);
        await SeedTenantAsync(app, "{}");
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "Operator");
        var request = new UpdateTenantRequest("Blocked Tenant", new TenantSettings(AutoSendCategories: []));

        var response = await client.PutAsJsonAsync("/tenants/current", request);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        audit.Entries.ShouldBeEmpty();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(row => row.Id == TenantId);
        tenant.Name.ShouldBe("Synthetic Tenant");
        tenant.Settings.RootElement.EnumerateObject().ShouldBeEmpty();
    }

    [Fact]
    public async Task Invalid_settings_are_rejected_without_persisting_or_auditing()
    {
        var audit = new RecordingAuditLog();
        await using var app = await CreateAppAsync(audit);
        await SeedTenantAsync(app, "{}");
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
        client.DefaultRequestHeaders.Add("X-Test-Sub", "admin-1");
        var request = new UpdateTenantRequest("Bad Tenant", new TenantSettings(
            AutoSendCategories: null,
            ApprovalTtlHours: 0,
            RefundMaxAmount: 0m,
            AutoSendConfidenceMin: 1.5m));

        var response = await client.PutAsJsonAsync("/tenants/current", request);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        audit.Entries.ShouldBeEmpty();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(row => row.Id == TenantId);
        tenant.Name.ShouldBe("Synthetic Tenant");
        tenant.Settings.RootElement.EnumerateObject().ShouldBeEmpty();
    }

    private static async Task SeedTenantAsync(WebApplication app, string settingsJson)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
        db.Tenants.Add(new Tenant
        {
            Id = TenantId,
            Name = "Synthetic Tenant",
            Slug = "synthetic",
            Settings = JsonDocument.Parse(settingsJson),
            CreatedAt = DateTimeOffset.Parse("2026-12-25T09:00:00Z")
        });
        await db.SaveChangesAsync();
    }

    private static async Task<WebApplication> CreateAppAsync(RecordingAuditLog? audit = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("test", _ => { });
        builder.Services.AddTriagentAuthorization();
        builder.Services.AddValidatorsFromAssemblyContaining<UpdateTenantRequestValidator>();
        builder.Services.AddScoped(typeof(ValidationEndpointFilter<>));
        builder.Services.AddSingleton<ITenantContext>(new FixedTenantContext(TenantId));
        var databaseName = Guid.NewGuid().ToString("N");
        builder.Services.AddDbContext<TriagentDbContext>(options => options.UseInMemoryDatabase(databaseName));
        builder.Services.RemoveAll<TriagentDbContext>();
        builder.Services.AddScoped<TriagentDbContext>(services => new TenantTestDbContext(
            services.GetRequiredService<DbContextOptions<TriagentDbContext>>()));
        builder.Services.AddScoped<IAuditLog>(_ => (IAuditLog?)audit ?? new RecordingAuditLog());
        builder.Services.AddSingleton<IKnowledgeBaseSearch, NoOpKnowledgeBaseSearch>();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapResourceEndpoints();
        await app.StartAsync();
        return app;
    }

    private sealed class TenantTestDbContext(DbContextOptions<TriagentDbContext> options) : TriagentDbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Ignore<User>();
            modelBuilder.Ignore<Connector>();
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
            modelBuilder.Entity<Tenant>().HasKey(tenant => tenant.Id);
            modelBuilder.Entity<Tenant>().Property(tenant => tenant.Settings)
                .HasConversion(
                    value => value.RootElement.GetRawText(),
                    value => JsonDocument.Parse(value));
        }
    }

    private sealed class FixedTenantContext(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId => tenantId;
    }

    private sealed class RecordingAuditLog : IAuditLog
    {
        public List<AuditWriteRequest> Entries { get; } = [];

        public void Write(AuditWriteRequest entry) => Entries.Add(entry);

        public Task<AuditEventPage> ReadAsync(AuditEventFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuditEventPage([], 0, filter.Page, filter.PageSize));
    }

    private sealed class NoOpKnowledgeBaseSearch : IKnowledgeBaseSearch
    {
        public Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<KnowledgeBaseHit>>([]);
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].FirstOrDefault() ?? "Operator";
            var subject = Request.Headers["X-Test-Sub"].FirstOrDefault() ?? "operator-1";
            var claims = new[] { new Claim("sub", subject), new Claim(ClaimTypes.Role, role) };
            var identity = new ClaimsIdentity(claims, "test");
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
