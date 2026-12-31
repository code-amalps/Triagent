using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Llm;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Tools;

namespace Triagent.UnitTests;

internal sealed class MutableTestTenantContext(Guid? tenantId) : ITenantContext
{
    public Guid? TenantId { get; set; } = tenantId;
}

internal sealed class OrchestratorTestTimeProvider(DateTimeOffset start) : TimeProvider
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

internal sealed class HookableLlmClient(ILlmClient inner) : ILlmClient
{
    private int _calls;

    public Func<LlmRequest, int, Task>? BeforeCall { get; set; }
    public List<LlmRequest> Requests { get; } = [];
    public string Provider => inner.Provider;

    public async Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        var index = Interlocked.Increment(ref _calls) - 1;
        Requests.Add(request);
        if (BeforeCall is { } hook) await hook(request, index);
        return await inner.CompleteAsync(request, cancellationToken);
    }
}

internal sealed class FakeKnowledgeBaseSearch : IKnowledgeBaseSearch
{
    public List<(string Query, int TopK)> Calls { get; } = [];
    public Exception? Failure { get; set; }

    public IReadOnlyList<KnowledgeBaseHit> Hits { get; set; } =
    [
        new KnowledgeBaseHit(Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"), "Refund policy",
            "Synthetic KB guidance for refunds.", ["billing", "refund"], DateTimeOffset.UnixEpoch)
    ];

    public Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default)
    {
        Calls.Add((query, topK));
        if (Failure is { } failure) throw failure;
        return Task.FromResult<IReadOnlyList<KnowledgeBaseHit>>(Hits.Take(topK).ToArray());
    }
}

internal sealed record FakeToolCall(string Tool, JsonElement Args, ToolInvocationContext Context);

/// <summary>
/// In-memory tool gateway double for orchestrator tests. It captures the full invocation context
/// (phase, allowlist, approval proof, idempotency key, policy) and fails closed on the allowlist
/// exactly like the real gateway, so tests prove the orchestrator supplies a valid context per phase.
/// </summary>
internal sealed class FakeToolGateway : IToolGateway
{
    public List<FakeToolCall> Calls { get; } = [];
    public Func<string, JsonElement, int, Task<ToolExecutionResult>?>? Interceptor { get; set; }
    public Dictionary<string, ToolExecutionResult> Overrides { get; } = new(StringComparer.Ordinal);
    public bool CustomerExists { get; set; } = true;
    public string CustomerEmail { get; set; } = "ana@example.test";
    public string OrdersJson { get; set; } =
        """[{"id":"ord-1","customerId":"cust-1","productId":"sku-1","status":"Delivered","deliveryDate":"2026-12-01","total":149.99,"refunded":0}]""";
    public string? SubscriptionJson { get; set; } =
        """{"id":"sub-1","customerId":"cust-1","status":"active","monthlyAmount":29,"renewalDate":"2027-01-01"}""";

    public async Task<ToolExecutionResult> ExecuteAsync(string toolName, JsonElement args, ToolInvocationContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var index = Calls.Count;
        Calls.Add(new FakeToolCall(toolName, args.Clone(), context));
        if (!ToolRegistry.TryGet(toolName, out var definition)) return ToolExecutionResult.UnknownTool(toolName);
        if (!context.Policy.AllowedTools.Contains(toolName, StringComparer.Ordinal))
            return ToolExecutionResult.Blocked(definition, [PolicyRuleIds.ToolNotAllowed], "The tool is not in the agent's allowed tools.");
        if (Interceptor is not null && Interceptor(toolName, args, index) is { } intercepted)
            return await intercepted;
        if (Overrides.TryGetValue(toolName, out var overridden)) return overridden;

        return toolName switch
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
        };
    }

    private ToolExecutionResult FindCustomer(ToolDefinition definition, JsonElement args)
    {
        var email = GetString(args, "email");
        if (!CustomerExists || !string.Equals(email, CustomerEmail, StringComparison.OrdinalIgnoreCase))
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

internal sealed class OrchestratorHarness : IAsyncDisposable
{
    public static readonly Guid TenantId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    public static readonly Guid ApproverId = Guid.Parse("99999999-1111-4111-8111-999999999999");
    public const string AgentPrompt = "You are the synthetic support triage agent.";

    private const string DefaultRefundActionArgs = """{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}""";

    public MutableTestTenantContext TenantContext { get; }
    public OrchestratorTestDbContext Db { get; }
    public ScriptedMockLlmClient ScriptedLlm { get; }
    public HookableLlmClient LlmClient { get; }
    public FakeKnowledgeBaseSearch Kb { get; } = new();
    public FakeToolGateway Tools { get; }
    public OrchestratorTestTimeProvider Time { get; }
    public DbContextOptions<TriagentDbContext> DbOptions { get; }
    public OrchestrationOptions Options { get; }
    public ExecutionOrchestrator Orchestrator { get; }
    public Tenant TenantRow { get; }
    public Agent Agent { get; }
    public Ticket Ticket { get; }
    public RecordingExecutionEventPublisher Events { get; }

    public OrchestratorHarness(
        OrchestrationOptions? options = null,
        string ticketSubject = "Where is my order?",
        string ticketBody = "Please tell me where my order is.",
        string customerEmail = "ana@example.test",
        string? tenantSettingsJson = null,
        bool seedDefaultAgent = true,
        bool seedPolicies = true,
        ILlmClient? llmClient = null,
        IExecutionEventPublisher? eventPublisher = null,
        string? ticketExternalId = null,
        IFaultInjector? faultInjector = null)
    {
        Events = eventPublisher as RecordingExecutionEventPublisher ?? new RecordingExecutionEventPublisher();
        TenantContext = new MutableTestTenantContext(TenantId);
        DbOptions = new DbContextOptionsBuilder<TriagentDbContext>()
            .UseInMemoryDatabase("orchestrator-" + Guid.NewGuid().ToString("N"))
            .AddInterceptors(new TenantSaveChangesInterceptor(TenantContext))
            .Options;
        Db = new OrchestratorTestDbContext(DbOptions, TenantContext);
        Time = new OrchestratorTestTimeProvider(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));
        Options = options ?? new OrchestrationOptions();
        ScriptedLlm = new ScriptedMockLlmClient();
        LlmClient = new HookableLlmClient(llmClient ?? ScriptedLlm);
        Tools = new FakeToolGateway { CustomerEmail = customerEmail };

        var llmOptions = new LlmOptions { Provider = LlmClient.Provider };
        var structured = new StructuredLlmService(LlmClient, new LlmCallRecorder(Db), new LlmPriceTable(llmOptions), llmOptions, Time,
            NullLogger<StructuredLlmService>.Instance);
        var audit = new AuditLogService(Db, Time);
        Orchestrator = new ExecutionOrchestrator(Db, TenantContext, structured, Kb, Tools, audit, Options, Time,
            NullLogger<ExecutionOrchestrator>.Instance, Events, faultInjector: faultInjector);

        TenantRow = new Tenant
        {
            Id = TenantId,
            Name = "Synthetic Tenant",
            Slug = "synthetic",
            Settings = JsonDocument.Parse(tenantSettingsJson ?? """{"classify_confidence_min":0.6,"approval_ttl_hours":24}"""),
            CreatedAt = Time.GetUtcNow()
        };
        Db.Tenants.Add(TenantRow);

        Agent = new Agent
        {
            Id = Guid.Parse("aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa"),
            TenantId = TenantId,
            Name = "Support Triage Agent",
            Description = "Synthetic test agent",
            SystemPrompt = AgentPrompt,
            Model = "scripted-mock",
            Temperature = 0.2m,
            AllowedTools = [.. ToolRegistry.PlanEligibleNames],
            IsDefault = true,
            IsEnabled = true,
            Version = 3,
            UpdatedAt = Time.GetUtcNow()
        };
        if (seedDefaultAgent) Db.Agents.Add(Agent);

        if (seedPolicies)
        {
            foreach (var tool in ToolRegistry.All)
            {
                Db.ToolPolicies.Add(new ToolPolicy
                {
                    Id = Guid.NewGuid(), TenantId = TenantId, ToolName = tool.Name, Enabled = true, UpdatedAt = Time.GetUtcNow()
                });
            }
        }

        Ticket = new Ticket
        {
            Id = Guid.Parse("bbbbbbbb-1111-4111-8111-bbbbbbbbbbbb"),
            TenantId = TenantId,
            ExternalId = ticketExternalId ?? "acme-retail-tic-1001",
            Source = "webhook",
            Subject = ticketSubject,
            Body = ticketBody,
            CustomerEmail = customerEmail,
            Status = "New",
            CreatedAt = Time.GetUtcNow(),
            UpdatedAt = Time.GetUtcNow()
        };
        Db.Tickets.Add(Ticket);
        Db.SaveChanges();
    }

    public Agent AddAgent(Guid id, bool isDefault = true, bool isEnabled = true, int version = 1,
        string systemPrompt = "You are the secondary synthetic support agent.", string[]? allowedTools = null,
        string model = "scripted-mock", decimal temperature = 0.2m)
    {
        var agent = new Agent
        {
            Id = id,
            TenantId = TenantId,
            Name = "Additional agent " + version,
            Description = "Synthetic secondary agent",
            SystemPrompt = systemPrompt,
            Model = model,
            Temperature = temperature,
            AllowedTools = allowedTools ?? [.. ToolRegistry.PlanEligibleNames],
            IsDefault = isDefault,
            IsEnabled = isEnabled,
            Version = version,
            UpdatedAt = Time.GetUtcNow()
        };
        Db.Agents.Add(agent);
        Db.SaveChanges();
        return agent;
    }

    public static string ClassificationJson(string category = "order_status", double confidence = 0.9,
        string summary = "Where is my order?", string priority = "normal", string? needsHumanReason = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["category"] = category,
            ["priority"] = priority,
            ["sentiment"] = "neutral",
            ["language"] = "en",
            ["confidence"] = confidence,
            ["summary"] = summary,
            ["needs_human_reason"] = needsHumanReason
        });

    public static string PlanJson(string? actionsJson = null, bool escalate = false, string? escalationReason = null,
        double confidence = 0.9) =>
        $$"""
        {"actions":[{{actionsJson ?? string.Empty}}],"escalate":{{(escalate ? "true" : "false")}},"escalation_reason":{{(escalationReason is null ? "null" : JsonSerializer.Serialize(escalationReason))}},"confidence":{{confidence.ToString("0.###", CultureInfo.InvariantCulture)}}}
        """;

    public static string ActionJson(string tool, string argsJson, string rationale = "Synthetic action.") =>
        $$"""{"tool":{{JsonSerializer.Serialize(tool)}},"args":{{argsJson}},"rationale":{{JsonSerializer.Serialize(rationale)}}}""";

    public static string ComposeJson(string body = "Hello from support.", string subject = "Re: Your request",
        string note = "Handled the request.") =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["reply_subject"] = subject,
            ["reply_body"] = body,
            ["internal_note"] = note
        });

    public string TicketReference => Ticket.ExternalId!;

    public string NoteArgs(string note, string? ticketId = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["ticket_id"] = ticketId ?? TicketReference, ["note"] = note });

    public static string RefundActionJson(string? argsJson = null, string rationale = "Refund the delivered order.") =>
        ActionJson("billing.issue_refund", argsJson ?? DefaultRefundActionArgs, rationale);

    public void EnqueueRefundScenario(string composeBody = "Your refund has been processed.")
    {
        ScriptedLlm.Enqueue(ClassificationJson("billing_refund", 0.92, "Refund for a damaged mug"), 100, 40, "scripted-mock");
        ScriptedLlm.Enqueue(PlanJson(RefundActionJson()), 200, 60, "scripted-mock");
        ScriptedLlm.Enqueue(ComposeJson(composeBody), 150, 50, "scripted-mock");
    }

    public void EnqueueOrderStatusScenario(string body = "Your order ord-1 was delivered on 2026-12-01.")
    {
        ScriptedLlm.Enqueue(ClassificationJson("order_status", 0.9, "Customer asks where the order is."), 100, 40, "scripted-mock");
        ScriptedLlm.Enqueue(PlanJson(ActionJson("helpdesk.add_internal_note", NoteArgs("Order lookup: ord-1=Delivered."), "Record order lookup.")), 200, 60, "scripted-mock");
        ScriptedLlm.Enqueue(ComposeJson(body), 150, 50, "scripted-mock");
    }

    public void EnqueueRefundPlanOnly() =>
        ScriptedLlm.Enqueue(PlanJson(RefundActionJson()), 200, 60, "scripted-mock");

    public void EnqueueComposeOnly(string body = "Your refund has been processed.") =>
        ScriptedLlm.Enqueue(ComposeJson(body), 150, 50, "scripted-mock");

    public async Task<ExecutionRunResult> StartRefundPausedAsync(string correlationId = "corr-refund-1")
    {
        EnqueueRefundScenario();
        return await Orchestrator.StartAsync(Ticket.Id, correlationId);
    }

    public async Task<List<ExecutionStep>> StepsAsync(Guid executionId) =>
        await Db.ExecutionSteps.Where(step => step.ExecutionId == executionId).OrderBy(step => step.Seq).ToListAsync();

    public async Task<Execution> ExecutionAsync(Guid executionId) =>
        await Db.Executions.SingleAsync(execution => execution.Id == executionId);

    public async Task<List<Approval>> ApprovalsAsync(Guid executionId) =>
        await Db.Approvals.Where(approval => approval.ExecutionId == executionId).OrderBy(approval => approval.RequestedAt)
            .ThenBy(approval => approval.Id).ToListAsync();

    public async Task DecideAsync(Guid approvalId, string status, Guid? decidedByUserId = null, string? note = null)
    {
        var approval = await Db.Approvals.SingleAsync(row => row.Id == approvalId);
        approval.Status = status;
        approval.DecidedByUserId = decidedByUserId;
        approval.DecidedAt = Time.GetUtcNow();
        approval.DecisionNote = note;
        await Db.SaveChangesAsync();
    }

    /// <summary>
    /// Simulates a worker crash at a step boundary: the target step is left Running with empty output,
    /// every later step is reset to Pending, and approvals created by the rewound steps are removed.
    /// Approvals belonging to earlier (still Succeeded) steps are preserved.
    /// </summary>
    public async Task RewindToStepAsync(Guid executionId, string kind)
    {
        var execution = await Db.Executions.SingleAsync(row => row.Id == executionId);
        var steps = await StepsAsync(executionId);
        var target = steps.Single(step => string.Equals(step.Kind, kind, StringComparison.Ordinal));
        var rewound = steps.Where(step => step.Seq >= target.Seq).ToList();
        var rewoundIds = rewound.Select(step => step.Id).ToHashSet();

        foreach (var step in rewound)
        {
            step.Status = ExecutionStepStatuses.Pending;
            step.StartedAt = null;
            step.EndedAt = null;
            step.LatencyMs = null;
            step.Error = null;
            step.IdempotencyKey = null;
            step.TokensIn = null;
            step.TokensOut = null;
            step.Input = JsonDocument.Parse("{}");
            step.Output = JsonDocument.Parse("{}");
        }
        target.Status = ExecutionStepStatuses.Running;
        target.StartedAt = Time.GetUtcNow();

        var approvals = await Db.Approvals.Where(approval => approval.ExecutionId == executionId).ToListAsync();
        foreach (var approval in approvals.Where(approval => approval.StepId is { } stepId && rewoundIds.Contains(stepId)))
            Db.Approvals.Remove(approval);

        // Model a crash at the rewind point: LLM calls recorded for the rewound steps never completed,
        // so they must not consume the execution's LLM-call budget on resume. Calls from earlier steps stay.
        var calls = await Db.LlmCalls.Where(call => call.ExecutionId == executionId).ToListAsync();
        foreach (var call in calls.Where(call => call.StepId is { } stepId && rewoundIds.Contains(stepId)))
            Db.LlmCalls.Remove(call);

        execution.Status = ExecutionStatuses.Running;
        execution.Outcome = ExecutionOutcomes.None;
        execution.CompletedAt = null;
        execution.Error = null;
        var ticket = await Db.Tickets.SingleAsync(row => row.Id == execution.TicketId);
        if (ticket.Status is TicketStatuses.Resolved or TicketStatuses.AwaitingApproval or TicketStatuses.Escalated or TicketStatuses.Failed)
            ticket.Status = TicketStatuses.Triaging;
        await Db.SaveChangesAsync();
    }

    public ValueTask DisposeAsync() => Db.DisposeAsync();
}

internal static class TicketStatuses
{
    public const string New = "New";
    public const string Triaging = "Triaging";
    public const string AwaitingApproval = "AwaitingApproval";
    public const string Resolved = "Resolved";
    public const string Escalated = "Escalated";
    public const string Failed = "Failed";
}
