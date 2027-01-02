using System.Globalization;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;
using Triagent.Api.Authorization;
using Triagent.Api.Resources;
using Triagent.Api.Tenancy;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Jobs;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Llm;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Tools;
using Xunit;

namespace Triagent.IntegrationTests.Security;

public sealed class ApprovalSecurityFixture : IAsyncLifetime
{
    public PostgreSqlContainer Postgres { get; } = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("triagent_approval_security_test")
        .WithUsername("triagent")
        .WithPassword("triagent_test_only")
        .Build();

    public string ConnectionString => Postgres.GetConnectionString();

    public async Task InitializeAsync()
    {
        await Postgres.StartAsync();
        var options = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(ConnectionString).Options;
        await using var db = new TriagentDbContext(options, new SecurityTenantContext(Guid.NewGuid()));
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await Postgres.DisposeAsync();
}

/// <summary>
/// Deterministic per-tenant user ids so the shared test database never reuses a primary key across tenants/tests.
/// </summary>
internal static class ApprovalSecurityIds
{
    public static Guid For(Guid tenantId, string slot)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{tenantId:N}:{slot}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}

internal sealed class SecurityTenantContext(Guid? tenantId) : ITenantContext
{
    public Guid? TenantId { get; set; } = tenantId;
}

internal sealed class SecurityTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    private long _elapsedTicks;

    public override DateTimeOffset GetUtcNow() => _now;
    public override long GetTimestamp() => _elapsedTicks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Advance(TimeSpan duration)
    {
        _now += duration;
        _elapsedTicks += duration.Ticks;
    }
}

internal sealed class SecurityFakeKnowledgeBaseSearch : IKnowledgeBaseSearch
{
    private readonly IReadOnlyList<KnowledgeBaseHit> _hits;

    public SecurityFakeKnowledgeBaseSearch(IReadOnlyList<KnowledgeBaseHit>? hits = null) =>
        _hits = hits ??
        [
            new KnowledgeBaseHit(Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"), "Refund policy",
                "Synthetic KB guidance for refunds.", ["billing", "refund"], DateTimeOffset.UnixEpoch)
        ];

    public List<string> Queries { get; } = [];

    public Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default)
    {
        Queries.Add(query);
        return Task.FromResult<IReadOnlyList<KnowledgeBaseHit>>(_hits.Take(topK).ToArray());
    }
}

internal sealed record SecurityToolCall(string Tool, JsonElement Args, ToolInvocationContext Context);

/// <summary>
/// Fail-closed tool gateway double for approval security tests. Every attempted tool call is captured so tests can
/// prove that refused or escalated approvals execute zero write tools.
/// </summary>
internal sealed class SecurityFakeToolGateway : IToolGateway
{
    public List<SecurityToolCall> Calls { get; } = [];
    public string CustomerEmail { get; set; } = "ana@example.test";
    public string OrdersJson { get; set; } =
        """[{"id":"ord-1","customerId":"cust-1","productId":"sku-1","status":"Delivered","deliveryDate":"2026-12-01","total":149.99,"refunded":0}]""";
    public string? SubscriptionJson { get; set; } =
        """{"id":"sub-1","customerId":"cust-1","status":"active","monthlyAmount":29,"renewalDate":"2027-01-01"}""";

    public Task<ToolExecutionResult> ExecuteAsync(string toolName, JsonElement args, ToolInvocationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        Calls.Add(new SecurityToolCall(toolName, args.Clone(), context));
        if (!ToolRegistry.TryGet(toolName, out var definition)) return Task.FromResult(ToolExecutionResult.UnknownTool(toolName));
        if (!context.Policy.AllowedTools.Contains(toolName, StringComparer.Ordinal))
            return Task.FromResult(ToolExecutionResult.Blocked(definition, [PolicyRuleIds.ToolNotAllowed],
                "The tool is not in the agent's allowed tools."));

        return Task.FromResult(toolName switch
        {
            "crm.find_customer" => FindCustomer(definition, args),
            "billing.get_orders" => ToolExecutionResult.Ok(definition, JsonDocument.Parse(OrdersJson).RootElement.Clone()),
            "billing.get_subscription" => SubscriptionJson is null
                ? ToolExecutionResult.NotFound(definition)
                : ToolExecutionResult.Ok(definition, JsonDocument.Parse(SubscriptionJson).RootElement.Clone()),
            "helpdesk.add_internal_note" => ToolExecutionResult.Ok(definition, new Dictionary<string, object?>
            {
                ["id"] = GetString(args, "ticket_id"), ["status"] = "open"
            }),
            "helpdesk.update_ticket" => ToolExecutionResult.Ok(definition, new Dictionary<string, object?>
            {
                ["id"] = GetString(args, "ticket_id"), ["status"] = "open"
            }),
            "helpdesk.add_reply" => ToolExecutionResult.Ok(definition, new Dictionary<string, object?>
            {
                ["id"] = GetString(args, "ticket_id"), ["replies"] = new[] { GetString(args, "body") }
            }),
            "helpdesk.get_ticket" => ToolExecutionResult.Ok(definition, new Dictionary<string, object?>
            {
                ["id"] = GetString(args, "ticket_id"), ["status"] = "open"
            }),
            "billing.issue_refund" => ToolExecutionResult.Ok(definition, new Dictionary<string, object?>
            {
                ["operation"] = "refund", ["resourceId"] = GetString(args, "order_id"),
                ["amount"] = GetDecimal(args, "amount"), ["status"] = "ok"
            }),
            "billing.cancel_subscription" => ToolExecutionResult.Ok(definition, new Dictionary<string, object?>
            {
                ["operation"] = "cancel_subscription", ["resourceId"] = GetString(args, "subscription_id"),
                ["effective"] = GetString(args, "effective"), ["status"] = "ok"
            }),
            "billing.apply_credit" => ToolExecutionResult.Ok(definition, new Dictionary<string, object?>
            {
                ["operation"] = "credit", ["resourceId"] = GetString(args, "customer_id"),
                ["amount"] = GetDecimal(args, "amount"), ["status"] = "ok"
            }),
            _ => ToolExecutionResult.UnknownTool(toolName)
        });
    }

    private ToolExecutionResult FindCustomer(ToolDefinition definition, JsonElement args)
    {
        var email = GetString(args, "email");
        if (!string.Equals(email, CustomerEmail, StringComparison.OrdinalIgnoreCase))
            return ToolExecutionResult.NotFound(definition);
        return ToolExecutionResult.Ok(definition, new Dictionary<string, object?>
        {
            ["id"] = "cust-1", ["email"] = email, ["firstName"] = "Ana", ["plan"] = "gold", ["status"] = "active"
        });
    }

    private static string? GetString(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static decimal? GetDecimal(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)
            ? number
            : null;
}

/// <summary>PostgreSQL-backed orchestrator harness for approval gating security tests.</summary>
internal sealed class ApprovalSecurityHarness : IAsyncDisposable
{
    private const string DefaultRefundActionArgs = """{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}""";

    public Guid TenantId { get; } = Guid.NewGuid();
    public Guid ApproverId { get; }
    public Guid SecondApproverId { get; }
    public SecurityTenantContext TenantContext { get; }
    public TriagentDbContext Db { get; }
    public ScriptedMockLlmClient ScriptedLlm { get; } = new();
    public SecurityFakeToolGateway Tools { get; } = new();
    public SecurityTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
    public IKnowledgeBaseSearch KnowledgeBase { get; }
    public AuditLogService Audit { get; }
    public ExecutionOrchestrator Orchestrator { get; }
    public Tenant TenantRow { get; }
    public Ticket Ticket { get; }

    public ApprovalSecurityHarness(string connectionString, string? tenantSettingsJson = null, Action<TriagentDbContext>? configurePolicies = null,
        string[]? allowedTools = null, string? ticketSubject = null, string? ticketBody = null,
        IKnowledgeBaseSearch? knowledgeBaseSearch = null, ILlmClient? llmClient = null)
    {
        ApproverId = ApprovalSecurityIds.For(TenantId, "approver1");
        SecondApproverId = ApprovalSecurityIds.For(TenantId, "approver2");
        TenantContext = new SecurityTenantContext(TenantId);
        var options = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(connectionString)
            .AddInterceptors(new TenantSaveChangesInterceptor(TenantContext)).Options;
        Db = new TriagentDbContext(options, TenantContext);
        var llmOptions = new LlmOptions { Provider = llmClient?.Provider ?? ScriptedLlm.Provider };
        var structured = new StructuredLlmService(llmClient ?? ScriptedLlm, new LlmCallRecorder(Db), new LlmPriceTable(llmOptions), llmOptions, Time,
            NullLogger<StructuredLlmService>.Instance);
        Audit = new AuditLogService(Db, Time);
        KnowledgeBase = knowledgeBaseSearch ?? new SecurityFakeKnowledgeBaseSearch();
        Orchestrator = new ExecutionOrchestrator(Db, TenantContext, structured, KnowledgeBase, Tools, Audit,
            new OrchestrationOptions(), Time, NullLogger<ExecutionOrchestrator>.Instance, NoOpExecutionEventPublisher.Instance);

        TenantRow = new Tenant
        {
            Id = TenantId, Name = "Synthetic Tenant", Slug = "synthetic-" + TenantId.ToString("N")[..12],
            Settings = JsonDocument.Parse(tenantSettingsJson ?? """{"classify_confidence_min":0.6,"approval_ttl_hours":24}"""),
            CreatedAt = Time.GetUtcNow()
        };
        Db.Tenants.Add(TenantRow);
        Db.Users.Add(SecurityUserRow(ApproverId, "Approver", "approver1@approval-sec.test"));
        Db.Users.Add(SecurityUserRow(SecondApproverId, "Approver", "approver2@approval-sec.test"));
        Db.Agents.Add(new Agent
        {
            Id = Guid.CreateVersion7(), TenantId = TenantId, Name = "Support Triage Agent", Description = "Synthetic test agent",
            SystemPrompt = "You are the synthetic support triage agent.", Model = "scripted-mock", Temperature = 0.2m,
            AllowedTools = allowedTools ?? [.. ToolRegistry.PlanEligibleNames], IsDefault = true, IsEnabled = true, Version = 3, UpdatedAt = Time.GetUtcNow()
        });
        foreach (var tool in ToolRegistry.All)
            Db.ToolPolicies.Add(new ToolPolicy { Id = Guid.NewGuid(), TenantId = TenantId, ToolName = tool.Name, Enabled = true, UpdatedAt = Time.GetUtcNow() });
        Ticket = new Ticket
        {
            Id = Guid.CreateVersion7(), TenantId = TenantId, ExternalId = "acme-retail-tic-1001", Source = "webhook",
            Subject = ticketSubject ?? "Where is my order?", Body = ticketBody ?? "Please tell me where my order is.",
            CustomerEmail = "ana@example.test", Status = "New", CreatedAt = Time.GetUtcNow(), UpdatedAt = Time.GetUtcNow()
        };
        Db.Tickets.Add(Ticket);
        if (configurePolicies is not null)
        {
            Db.SaveChanges();
            configurePolicies(Db);
        }
        Db.SaveChanges();
    }

    private User SecurityUserRow(Guid id, string role, string email) => new()
    {
        Id = id, TenantId = TenantId, Email = email, DisplayName = "Synthetic " + role, PasswordHash = "synthetic-hash", Role = role,
        IsActive = true, CreatedAt = Time.GetUtcNow()
    };

    public static string ClassificationJson(string category = "billing_refund", double confidence = 0.92, string summary = "Refund request",
        string? needsHumanReason = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["category"] = category, ["priority"] = "normal", ["sentiment"] = "neutral", ["language"] = "en",
            ["confidence"] = confidence, ["summary"] = summary, ["needs_human_reason"] = needsHumanReason
        });

    public static string PlanJson(string actionsJson) =>
        $$"""{"actions":[{{actionsJson}}],"escalate":false,"escalation_reason":null,"confidence":0.9}""";

    public static string ActionJson(string tool, string argsJson, string rationale = "Synthetic action.") =>
        $$"""{"tool":{{JsonSerializer.Serialize(tool)}},"args":{{argsJson}},"rationale":{{JsonSerializer.Serialize(rationale)}}}""";

    public static string ComposeJson(string body = "Your refund has been processed.") =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["reply_subject"] = "Re: Your request", ["reply_body"] = body, ["internal_note"] = "Handled the request."
        });

    public void EnqueueScenario(string tool, string argsJson, string category = "billing_refund")
    {
        ScriptedLlm.Enqueue(ClassificationJson(category, 0.92, "Synthetic action"), 100, 40, "scripted-mock");
        ScriptedLlm.Enqueue(PlanJson(ActionJson(tool, argsJson)), 200, 60, "scripted-mock");
        ScriptedLlm.Enqueue(ComposeJson(), 150, 50, "scripted-mock");
    }

    public void EnqueueRefundScenario() => EnqueueScenario("billing.issue_refund", DefaultRefundActionArgs);

    public async Task<ExecutionRunResult> StartRefundPausedAsync(string correlationId = "corr-refund-security", Guid? initiatedByUserId = null)
    {
        EnqueueRefundScenario();
        return await Orchestrator.StartAsync(Ticket.Id, correlationId, initiatedByUserId);
    }

    public async Task<ExecutionRunResult> StartPausedAsync(string tool, string argsJson, string correlationId,
        string category = "billing_refund", Guid? initiatedByUserId = null)
    {
        EnqueueScenario(tool, argsJson, category);
        return await Orchestrator.StartAsync(Ticket.Id, correlationId, initiatedByUserId);
    }

    public async Task<List<ExecutionStep>> StepsAsync(Guid executionId) =>
        await Db.ExecutionSteps.Where(step => step.ExecutionId == executionId).OrderBy(step => step.Seq).ToListAsync();

    public async Task<List<Approval>> ApprovalsAsync(Guid executionId) =>
        await Db.Approvals.Where(approval => approval.ExecutionId == executionId).OrderBy(approval => approval.RequestedAt)
            .ThenBy(approval => approval.Id).ToListAsync();

    public async Task<List<AuditEvent>> AuditEventsAsync(Guid executionId) =>
        await Db.AuditEvents.Where(row => row.ExecutionId == executionId).OrderBy(row => row.OccurredAt).ThenBy(row => row.Id).ToListAsync();

    public async Task DecideAsync(Guid approvalId, string status, Guid? decidedByUserId = null, string? note = null)
    {
        var approval = await Db.Approvals.SingleAsync(row => row.Id == approvalId);
        approval.Status = status;
        approval.DecidedByUserId = decidedByUserId;
        approval.DecidedAt = Time.GetUtcNow();
        approval.DecisionNote = note;
        await Db.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync() => await Db.DisposeAsync();
}

internal sealed class SecurityJobQueue : IJobQueue
{
    public List<(Guid TenantId, string Type, string PayloadJson, string CorrelationId)> Enqueued { get; } = [];

    public Task<Guid> EnqueueAsync(Guid tenantId, string type, string payloadJson, string correlationId, int maxAttempts = 5,
        CancellationToken cancellationToken = default)
    {
        Enqueued.Add((tenantId, type, payloadJson, correlationId));
        return Task.FromResult(Guid.NewGuid());
    }

    public Task<JobLease?> ClaimNextAsync(string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<bool> HeartbeatAsync(Guid jobId, string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<bool> CompleteAsync(Guid jobId, string workerId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<JobFailureResult?> FailAsync(Guid jobId, string workerId, string safeErrorCode, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<JobPage> ListAsync(Guid tenantId, string? status, int page, int pageSize, CancellationToken cancellationToken = default) =>
        Task.FromResult(new JobPage([], 0, page, pageSize));

    public Task<JobReplayResult> ReplayAsync(Guid tenantId, Guid jobId, CancellationToken cancellationToken = default) =>
        Task.FromResult(JobReplayResult.NotFound());

    public Task<bool> AttachExecutionAsync(Guid jobId, Guid tenantId, Guid executionId, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);
}

/// <summary>Approval API host backed by PostgreSQL for HTTP-level approval security tests.</summary>
internal sealed class ApprovalSecurityApiHost : IAsyncDisposable
{
    public static readonly Guid BaseApproverId = Guid.Parse("77777777-1111-4111-8111-777777777777");
    public static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-12-23T10:00:00Z");

    private readonly WebApplication _app;

    private ApprovalSecurityApiHost(WebApplication app, SecurityTimeProvider time, SecurityJobQueue jobs)
    {
        _app = app;
        Time = time;
        Jobs = jobs;
    }

    public SecurityTimeProvider Time { get; }
    public SecurityJobQueue Jobs { get; }

    public static async Task<ApprovalSecurityApiHost> StartAsync(string connectionString)
    {
        var time = new SecurityTimeProvider(BaseTime.AddHours(1));
        var jobs = new SecurityJobQueue();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, SecurityTestAuthenticationHandler>("test", _ => { });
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
        builder.Services.AddSingleton<IJobQueue>(jobs);
        builder.Services.AddSingleton<IExecutionEventPublisher>(NoOpExecutionEventPublisher.Instance);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapApprovalEndpoints();
        await app.StartAsync();
        return new ApprovalSecurityApiHost(app, time, jobs);
    }

    public HttpClient Client(string role, Guid tenantId, Guid? userId = null)
    {
        var client = _app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        client.DefaultRequestHeaders.Add("X-Test-Tenant", tenantId.ToString("D"));
        client.DefaultRequestHeaders.Add("X-Test-Sub", (userId ?? ApprovalSecurityIds.For(tenantId, "approver1")).ToString("D"));
        return client;
    }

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

    private sealed class SecurityTestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].FirstOrDefault() ?? "Approver";
            var tenant = Request.Headers["X-Test-Tenant"].FirstOrDefault() ?? Guid.Empty.ToString("D");
            var sub = Request.Headers["X-Test-Sub"].FirstOrDefault() ?? BaseApproverId.ToString("D");
            var claims = new[] { new Claim("sub", sub), new Claim("tid", tenant), new Claim(ClaimTypes.Role, role) };
            var identity = new ClaimsIdentity(claims, "test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
