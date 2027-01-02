using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;
using Triagent.Api.Authorization;
using Triagent.Api.Jobs;
using Triagent.Api.Resources;
using Triagent.Api.Tenancy;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Jobs;
using Triagent.Application.Orchestration;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Jobs;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Tools;
using Triagent.MockSystems;
using Xunit;
using PersistenceTicket = Triagent.Infrastructure.Persistence.Ticket;

namespace Triagent.IntegrationTests.Reliability;

/// <summary>
/// Shared PostgreSQL container and loopback MockSystems host for the M5-S01 reliability suite.
/// PostgreSQL is required for advisory transaction locks, unique constraints and job-queue enqueue inside transactions.
/// </summary>
public sealed class ReliabilityFixture : IAsyncLifetime
{
    public static readonly Guid MockTenantId = Guid.Parse("b8a6d2c4-5e6f-4a7b-9c8d-0e1f2a3b4c5d");
    public static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-12-30T10:00:00Z");

    public PostgreSqlContainer Postgres { get; } = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("triagent_reliability_test")
        .WithUsername("triagent")
        .WithPassword("triagent_test_only")
        .Build();

    public string ConnectionString => Postgres.GetConnectionString();
    public ReliabilityMockSystemsServer Mock { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await Postgres.StartAsync();
        var setupOptions = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(ConnectionString).Options;
        await using (var setup = new TriagentDbContext(setupOptions, new FixedTenantContext(MockTenantId)))
        {
            await setup.Database.MigrateAsync();
        }

        Mock = await ReliabilityMockSystemsServer.StartAsync();

        var tenantContext = new FixedTenantContext(MockTenantId);
        var options = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(ConnectionString)
            .AddInterceptors(new TenantSaveChangesInterceptor(tenantContext)).Options;
        await using var db = new TriagentDbContext(options, tenantContext);
        db.Tenants.Add(new Tenant
        {
            Id = MockTenantId, Name = "Acme Retail", Slug = "acme-retail",
            Settings = System.Text.Json.JsonDocument.Parse("{}"), CreatedAt = BaseTime
        });
        foreach (var kind in new[] { "crm", "billing", "helpdesk", "email" })
        {
            db.Connectors.Add(new Connector
            {
                Id = Guid.NewGuid(), TenantId = MockTenantId, Kind = kind, Name = "Mock " + kind,
                BaseUrl = Mock.BaseAddress.ToString(), AuthType = "none", IsEnabled = true, CreatedAt = BaseTime
            });
        }
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (Mock is not null) await Mock.DisposeAsync();
        await Postgres.DisposeAsync();
    }
}

public sealed class ReliabilityMockSystemsServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private ReliabilityMockSystemsServer(WebApplication app, Uri baseAddress)
    {
        _app = app;
        BaseAddress = baseAddress;
    }

    public Uri BaseAddress { get; }
    public MockSystemsState State => _app.Services.GetRequiredService<MockSystemsState>();

    public static async Task<ReliabilityMockSystemsServer> StartAsync()
    {
        var app = MockSystemsApi.Configure([], builder =>
        {
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.WebHost.UseKestrel();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        });
        await app.StartAsync();
        var url = app.Urls.First();
        if (!url.EndsWith('/')) url += "/";
        return new ReliabilityMockSystemsServer(app, new Uri(url));
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

public sealed class ReliabilityTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan duration) => _now += duration;
}

public sealed class FixedTenantContext(Guid? tenantId) : ITenantContext
{
    public Guid? TenantId { get; } = tenantId;
}

/// <summary>PostgreSQL-backed API host exposing approval, execution, and webhook endpoints with the real job queue.</summary>
public sealed class ReliabilityApiHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private ReliabilityApiHost(WebApplication app, ReliabilityTimeProvider time)
    {
        _app = app;
        Time = time;
    }

    public ReliabilityTimeProvider Time { get; }

    public static async Task<ReliabilityApiHost> StartAsync(string connectionString, ReliabilityTimeProvider time,
        IReadOnlyDictionary<Guid, string>? webhookSecrets = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (webhookSecrets is { Count: > 0 })
        {
            builder.Configuration.AddInMemoryCollection(webhookSecrets.ToDictionary(
                pair => $"Webhooks:TenantSecrets:{pair.Key:D}", pair => (string?)pair.Value));
        }
        builder.Services.AddAuthentication("test")
            .AddScheme<AuthenticationSchemeOptions, ReliabilityTestAuthenticationHandler>("test", _ => { });
        builder.Services.AddTriagentAuthorization();
        builder.Services.AddValidatorsFromAssemblyContaining<CreateTicketRequestValidator>();
        builder.Services.AddScoped(typeof(ValidationEndpointFilter<>));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IJobTenantScope, JobTenantScope>();
        builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
        builder.Services.AddScoped<TenantSaveChangesInterceptor>();
        builder.Services.AddDbContext<TriagentDbContext>((services, options) => options.UseNpgsql(connectionString)
            .AddInterceptors(services.GetRequiredService<TenantSaveChangesInterceptor>()));
        builder.Services.AddScoped<IAuditLog, AuditLogService>();
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Services.AddScoped<IJobQueue, PostgresJobQueue>();
        builder.Services.AddSingleton<IRetryDelayProvider, ExponentialRetryDelayProvider>();
        builder.Services.AddScoped<IIntakeRunScheduler, DurableIntakeRunScheduler>();
        builder.Services.AddSingleton<IExecutionEventPublisher>(NoOpExecutionEventPublisher.Instance);
        builder.Services.AddScoped<IExecutionPreparer, ExecutionPreparer>();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapApprovalEndpoints();
        app.MapExecutionEndpoints();
        app.MapAdminJobEndpoints();
        app.MapWebhookEndpoints();
        await app.StartAsync();
        return new ReliabilityApiHost(app, time);
    }

    public HttpClient Client(string role, Guid tenantId, Guid userId)
    {
        var client = _app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        client.DefaultRequestHeaders.Add("X-Test-Tenant", tenantId.ToString("D"));
        client.DefaultRequestHeaders.Add("X-Test-Sub", userId.ToString("D"));
        return client;
    }

    public HttpClient AnonymousClient() => _app.GetTestClient();

    public async Task SeedAsync(Guid tenantId, Action<TriagentDbContext> seed)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var tenantScope = scope.ServiceProvider.GetRequiredService<IJobTenantScope>();
        using (tenantScope.Begin(tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
            seed(db);
            await db.SaveChangesAsync();
        }
    }

    public async Task AssertAsync(Guid tenantId, Func<TriagentDbContext, Task> assert)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var tenantScope = scope.ServiceProvider.GetRequiredService<IJobTenantScope>();
        using (tenantScope.Begin(tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
            await assert(db);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private sealed class ReliabilityTestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].FirstOrDefault() ?? "Operator";
            var tenant = Request.Headers["X-Test-Tenant"].FirstOrDefault() ?? Guid.Empty.ToString("D");
            var sub = Request.Headers["X-Test-Sub"].FirstOrDefault() ?? Guid.Empty.ToString("D");
            var claims = new[] { new Claim("sub", sub), new Claim("tid", tenant), new Claim(ClaimTypes.Role, role) };
            var identity = new ClaimsIdentity(claims, "test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}

/// <summary>PostgreSQL-backed ToolGateway wired to the real connector factory and loopback MockSystems.</summary>
public sealed class ReliabilityGatewayHarness : IAsyncDisposable
{
    public FixedTenantContext TenantContext { get; } = new(ReliabilityFixture.MockTenantId);
    public ReliabilityTimeProvider Time { get; } = new(ReliabilityFixture.BaseTime);
    public TriagentDbContext Db { get; }
    public AuditLogService Audit { get; }
    public ToolGateway Gateway { get; }

    public ReliabilityGatewayHarness(ReliabilityFixture fixture)
    {
        var options = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(fixture.ConnectionString)
            .AddInterceptors(new TenantSaveChangesInterceptor(TenantContext)).Options;
        Db = new TriagentDbContext(options, TenantContext);
        Audit = new AuditLogService(Db, Time);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Connectors:AllowPrivateNetworks"] = "true"
        }).Build();
        var factory = new ConnectorClientFactory([], new ConnectorAddressGuard(new SystemConnectorDnsResolver()));
        Gateway = new ToolGateway(Db, factory, new EmptyKnowledgeBaseSearch(), configuration, TenantContext, Audit,
            NullLogger<ToolGateway>.Instance, Time);
    }

    /// <summary>
    /// Clears gateway idempotency rows for the shared MockSystems tenant between scenarios. Audit events are
    /// append-only by database trigger and executions are retained so their audit foreign keys stay valid.
    /// </summary>
    public async Task ResetAsync() => await Db.IdempotencyRecords.ExecuteDeleteAsync();

    /// <summary>Seeds a parent execution so gateway audit events satisfy the audit_events -> executions foreign key.</summary>
    public async Task SeedExecutionAsync(Guid executionId)
    {
        var ticketId = Guid.NewGuid();
        Db.Tickets.Add(new PersistenceTicket
        {
            Id = ticketId, TenantId = ReliabilityFixture.MockTenantId, Source = "manual",
            Subject = "Synthetic reliability gateway ticket", Body = "Synthetic ticket body.",
            CustomerEmail = "ana@example.test", Status = "New",
            CreatedAt = ReliabilityFixture.BaseTime, UpdatedAt = ReliabilityFixture.BaseTime
        });
        Db.Executions.Add(new Execution
        {
            Id = executionId, TenantId = ReliabilityFixture.MockTenantId, TicketId = ticketId,
            Status = "Running", Outcome = "None", CorrelationId = "corr-reliability-gateway",
            AgentConfigSnapshot = System.Text.Json.JsonDocument.Parse("{}"),
            CreatedAt = ReliabilityFixture.BaseTime
        });
        await Db.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync() => await Db.DisposeAsync();

    private sealed class EmptyKnowledgeBaseSearch : IKnowledgeBaseSearch
    {
        public Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<KnowledgeBaseHit>>([]);
    }
}
