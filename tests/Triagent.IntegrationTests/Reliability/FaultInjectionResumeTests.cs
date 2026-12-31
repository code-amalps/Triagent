using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Llm;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Tools;
using Triagent.MockSystems;
using Xunit;
using PersistenceTicket = Triagent.Infrastructure.Persistence.Ticket;

namespace Triagent.IntegrationTests.Reliability;

/// <summary>
/// M5-S02 PostgreSQL-backed fault-injection resume proof. The real orchestrator, real ToolGateway, real
/// connectors and loopback MockSystems run a scripted-mock refund execution while a test-only IFaultInjector
/// crashes at ToolCall/Reply step boundaries; resuming yields exactly one refund effect, one reply effect,
/// and one call per LLM purpose (classify, plan, compose).
/// </summary>
public sealed class FaultInjectionResumeTests(ReliabilityFixture fixture) : IClassFixture<ReliabilityFixture>
{
    private static readonly Guid ApproverId = Guid.Parse("f0f0f0f0-1111-4111-8111-f0f0f0f0f0f0");
    private const string TenantSlug = "acme-retail";

    public static IEnumerable<object[]> CrashBoundaries()
    {
        // Each case uses a distinct delivered order and customer so policy history from earlier cases in the
        // shared PostgreSQL fixture never trips the refund velocity or per-tool hourly rate limit.
        yield return [ExecutionStepKinds.ToolCall, FaultBoundary.AfterStepStart, "acme-retail-ord-003", "cara.silva0@example.test"];
        yield return [ExecutionStepKinds.ToolCall, FaultBoundary.AfterStepCompleted, "acme-retail-ord-007", "gus.silva0@example.test"];
        yield return [ExecutionStepKinds.Reply, FaultBoundary.AfterStepStart, "acme-retail-ord-011", "ana.patel0@example.test"];
        yield return [ExecutionStepKinds.Reply, FaultBoundary.AfterStepCompleted, "acme-retail-ord-015", "eli.patel0@example.test"];
    }

    [Theory]
    [MemberData(nameof(CrashBoundaries))]
    public async Task Crash_at_write_step_boundary_resumes_without_repeating_llm_steps_or_duplicate_connector_effects(
        string targetKind, FaultBoundary targetBoundary, string orderId, string customerEmail)
    {
        fixture.Mock.State.Reset();
        await using var harness = new ReliabilityGatewayHarness(fixture);
        await harness.ResetAsync();
        await SeedOrchestratorPrerequisitesAsync(harness.Db);
        var mockTicket = fixture.Mock.State.ImportTicket(TenantSlug, "fi-" + Guid.NewGuid().ToString("N")[..10], customerEmail,
            "Refund request for a damaged mug")!;
        var ticket = new PersistenceTicket
        {
            Id = Guid.CreateVersion7(), TenantId = ReliabilityFixture.MockTenantId, ExternalId = mockTicket.Id,
            Source = "manual", Subject = "Refund request for a damaged mug", Body = "The mug arrived damaged; please refund it.",
            CustomerEmail = customerEmail, Status = "New", CreatedAt = harness.Time.GetUtcNow(), UpdatedAt = harness.Time.GetUtcNow()
        };
        harness.Db.Tickets.Add(ticket);
        await harness.Db.SaveChangesAsync();

        var scripted = new ScriptedMockLlmClient();
        scripted.Enqueue(ClassificationJson(), 100, 40, "scripted-mock");
        scripted.Enqueue(PlanJson(orderId), 200, 60, "scripted-mock");
        scripted.Enqueue(ComposeJson("Your refund has been processed."), 150, 50, "scripted-mock");
        var llmOptions = new LlmOptions { Provider = scripted.Provider };
        var structured = new StructuredLlmService(scripted, new LlmCallRecorder(harness.Db), new LlmPriceTable(llmOptions),
            llmOptions, harness.Time, NullLogger<StructuredLlmService>.Instance);
        var injector = new ScriptedFaultInjector(targetKind, targetBoundary);
        var orchestrator = new ExecutionOrchestrator(harness.Db, harness.TenantContext, structured, new EmptyKnowledgeBaseSearch(),
            harness.Gateway, harness.Audit, new OrchestrationOptions(), harness.Time, NullLogger<ExecutionOrchestrator>.Instance,
            NoOpExecutionEventPublisher.Instance, null, injector);

        var crashes = 0;
        Guid? executionId = null;
        ExecutionRunResult? result = null;
        for (var attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                result = executionId is null
                    ? await orchestrator.StartAsync(ticket.Id, "corr-fi-" + targetKind.ToLowerInvariant() + "-" + targetBoundary)
                    : await orchestrator.ResumeAsync(executionId.Value);
            }
            catch (SimulatedWorkerCrashException crash)
            {
                crashes++;
                crash.StepKind.ShouldBe(targetKind);
                crash.Boundary.ShouldBe(targetBoundary);
                executionId ??= (await harness.Db.Executions.SingleAsync(row => row.TicketId == ticket.Id)).Id;
                crash.ExecutionId.ShouldBe(executionId.Value);
                continue;
            }

            executionId ??= result!.ExecutionId;
            if (result!.Status is ExecutionStatuses.Succeeded or ExecutionStatuses.Failed or ExecutionStatuses.Abstained or ExecutionStatuses.Cancelled)
                break;

            if (result.Status == ExecutionStatuses.AwaitingApproval)
            {
                var pending = await harness.Db.Approvals.Where(row => row.ExecutionId == executionId.Value && row.Status == "Pending").ToListAsync();
                pending.ShouldNotBeEmpty();
                foreach (var approval in pending)
                {
                    approval.Status = "Approved";
                    approval.DecidedByUserId = ApproverId;
                    approval.DecidedAt = harness.Time.GetUtcNow();
                }
                await harness.Db.SaveChangesAsync();
                continue;
            }

            throw new InvalidOperationException($"Unexpected execution status '{result.Status}'.");
        }

        result.ShouldNotBeNull();
        result!.Status.ShouldBe(ExecutionStatuses.Succeeded, $"execution error: {result.Error}");
        result.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        injector.FiredCount.ShouldBe(1);
        crashes.ShouldBe(1);

        var execution = await harness.Db.Executions.SingleAsync(row => row.Id == executionId!.Value);
        execution.Status.ShouldBe(ExecutionStatuses.Succeeded);
        execution.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        var steps = await harness.Db.ExecutionSteps.Where(row => row.ExecutionId == executionId!.Value).OrderBy(row => row.Seq).ToListAsync();
        steps.Select(step => step.Kind).ShouldBe(ExecutionStepKinds.All);
        steps.ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        (await harness.Db.Tickets.SingleAsync(row => row.Id == ticket.Id)).Status.ShouldBe("Resolved");

        scripted.Requests.Select(request => request.Purpose).ShouldBe(
            new[] { LlmPurposes.Classify, LlmPurposes.Plan, LlmPurposes.Compose });
        (await harness.Db.LlmCalls.CountAsync(row => row.ExecutionId == executionId!.Value)).ShouldBe(3);

        var refunded = fixture.Mock.State.Orders(TenantSlug).Single(order => order.Id == orderId).Refunded;
        refunded.ShouldBe(10m);
        var storedTicket = fixture.Mock.State.Tickets(TenantSlug).Single(row => row.Id == mockTicket.Id);
        storedTicket.Replies.ShouldBe(["Your refund has been processed."]);
        fixture.Mock.State.DuplicateSuppressed.ShouldBe(0L);
        var idempotency = await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync();
        idempotency.Count.ShouldBe(2);
        idempotency.ShouldAllBe(row => row.Status == ToolIdempotencyStatuses.Succeeded && row.Response != null);
        var approvals = await harness.Db.Approvals.Where(row => row.ExecutionId == executionId!.Value).ToListAsync();
        approvals.Count.ShouldBe(2);
        approvals.ShouldAllBe(row => row.Status == "Approved");
        approvals.Select(row => row.ToolName).ShouldBe(new[] { "billing.issue_refund", "helpdesk.add_reply" });
    }

    private static async Task SeedOrchestratorPrerequisitesAsync(TriagentDbContext db)
    {
        var tenantId = ReliabilityFixture.MockTenantId;
        if (!await db.Agents.AnyAsync(row => row.TenantId == tenantId && row.IsDefault && row.IsEnabled))
        {
            db.Agents.Add(new Agent
            {
                Id = Guid.CreateVersion7(), TenantId = tenantId, Name = "Reliability Triage Agent",
                Description = "Synthetic reliability agent", SystemPrompt = "You are the synthetic support triage agent.",
                Model = "scripted-mock", Temperature = 0.2m, AllowedTools = [.. ToolRegistry.PlanEligibleNames],
                IsDefault = true, IsEnabled = true, Version = 1, UpdatedAt = ReliabilityFixture.BaseTime
            });
        }
        var existingPolicies = await db.ToolPolicies.Where(row => row.TenantId == tenantId).Select(row => row.ToolName).ToListAsync();
        foreach (var tool in ToolRegistry.All.Where(tool => !existingPolicies.Contains(tool.Name)))
        {
            db.ToolPolicies.Add(new ToolPolicy
            {
                Id = Guid.CreateVersion7(), TenantId = tenantId, ToolName = tool.Name, Enabled = true, UpdatedAt = ReliabilityFixture.BaseTime
            });
        }
        if (!await db.Users.AnyAsync(row => row.Id == ApproverId))
        {
            db.Users.Add(new User
            {
                Id = ApproverId, TenantId = tenantId, Email = "reliability-approver@example.test", DisplayName = "Synthetic Approver",
                PasswordHash = "synthetic-hash", Role = "Approver", IsActive = true, CreatedAt = ReliabilityFixture.BaseTime
            });
        }
        await db.SaveChangesAsync();
    }

    private static string ClassificationJson() => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["category"] = "billing_refund", ["priority"] = "normal", ["sentiment"] = "neutral", ["language"] = "en",
        ["confidence"] = 0.92, ["summary"] = "Refund request for a damaged mug", ["needs_human_reason"] = null
    });

    private static string PlanJson(string orderId) =>
        $$"""
        {"actions":[{"tool":"billing.issue_refund","args":{"order_id":"{{orderId}}","amount":10,"currency":"USD","reason_code":"damaged"},"rationale":"Refund the delivered order."}],"escalate":false,"escalation_reason":null,"confidence":0.9}
        """;

    private static string ComposeJson(string body) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["reply_subject"] = "Re: Your request", ["reply_body"] = body, ["internal_note"] = "Handled the request."
    });

    private sealed class EmptyKnowledgeBaseSearch : IKnowledgeBaseSearch
    {
        public Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<KnowledgeBaseHit>>([]);
    }
}

internal sealed class ScriptedFaultInjector(string targetStepKind, FaultBoundary targetBoundary, int crashes = 1) : IFaultInjector
{
    private readonly object gate = new();
    private int remaining = crashes;

    public int FiredCount { get; private set; }

    public void OnStepBoundary(Guid executionId, string stepKind, FaultBoundary boundary)
    {
        lock (gate)
        {
            if (remaining <= 0
                || boundary != targetBoundary
                || !string.Equals(stepKind, targetStepKind, StringComparison.Ordinal))
                return;

            remaining--;
            FiredCount++;
            throw new SimulatedWorkerCrashException(executionId, stepKind, boundary);
        }
    }
}
