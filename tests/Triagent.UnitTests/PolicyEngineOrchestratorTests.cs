using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

/// <summary>
/// Orchestrator-level M4-S01 policy tests: tenant thresholds, rule IDs in audit events at plan,
/// execution-time, approval-resume and reply stages, velocity history and POL-052 auto-send.
/// All tickets, customers and orders are synthetic test fixtures.
/// </summary>
public sealed class PolicyEngineOrchestratorTests
{
    private const string AutoSendOrderStatusSettings =
        """{"classify_confidence_min":0.6,"approval_ttl_hours":24,"auto_send_replies":true,"auto_send_categories":["order_status"],"auto_send_confidence_min":0.85}""";

    [Fact]
    public async Task Refund_and_reply_policy_decisions_are_audited_with_rule_ids_at_every_stage()
    {
        await using var harness = new OrchestratorHarness();
        var paused = await harness.StartRefundPausedAsync("corr-policy-audit");
        var refundApproval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();

        refundApproval.PolicyRuleIds.ShouldBe([PolicyRuleIds.WriteHighApproval]);
        var planEvents = await AuditEventsAsync(harness, paused.ExecutionId);
        planEvents.ShouldContain(row => row.Action == "policy.decision"
            && JsonString(row, "phase") == "plan"
            && JsonString(row, "tool") == "billing.issue_refund"
            && JsonString(row, "decision") == PolicyDecisions.RequireApproval
            && JsonRules(row).SequenceEqual(new[] { PolicyRuleIds.WriteHighApproval }));

        var steps = await harness.StepsAsync(paused.ExecutionId);
        var policyCheck = steps.Single(step => step.Kind == ExecutionStepKinds.PolicyCheck);
        var decision = policyCheck.Output.RootElement.GetProperty("decisions").EnumerateArray().Single();
        decision.GetProperty("ruleIds").EnumerateArray().Select(rule => rule.GetString())
            .ShouldBe(new[] { PolicyRuleIds.WriteHighApproval });

        await harness.DecideAsync(refundApproval.Id, "Approved", OrchestratorHarness.ApproverId);
        var replyWait = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);
        replyWait.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        var approvalsAfterRefund = await harness.ApprovalsAsync(paused.ExecutionId);
        var replyApproval = approvalsAfterRefund.Single(row => row.ToolName == "helpdesk.add_reply");
        replyApproval.Status.ShouldBe("Pending");
        replyApproval.PolicyRuleIds.ShouldBe([PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend]);
        harness.Tools.Calls.Count(call => call.Tool == "billing.issue_refund").ShouldBe(1);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");

        var events = await AuditEventsAsync(harness, paused.ExecutionId);
        events.ShouldContain(row => row.Action == "policy.decision"
            && JsonString(row, "phase") == "execution_time"
            && JsonString(row, "tool") == "billing.issue_refund"
            && JsonString(row, "decision") == PolicyDecisions.RequireApproval
            && JsonRules(row).SequenceEqual(new[] { PolicyRuleIds.WriteHighApproval }));
        events.ShouldContain(row => row.Action == "policy.decision"
            && JsonString(row, "phase") == "approval_resume"
            && JsonString(row, "tool") == "billing.issue_refund"
            && JsonRules(row).SequenceEqual(new[] { PolicyRuleIds.WriteHighApproval }));
        events.ShouldContain(row => row.Action == "policy.decision"
            && JsonString(row, "phase") == "reply_stage"
            && JsonString(row, "tool") == "helpdesk.add_reply"
            && JsonString(row, "decision") == PolicyDecisions.RequireApproval
            && JsonRules(row).SequenceEqual(new[] { PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend }));

        await harness.DecideAsync(replyApproval.Id, "Approved", OrchestratorHarness.ApproverId);
        var done = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);
        done.Status.ShouldBe(ExecutionStatuses.Succeeded);
        done.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_reply").ShouldBe(1);
        var finalEvents = await AuditEventsAsync(harness, paused.ExecutionId);
        finalEvents.Count(row => row.Action == "policy.decision" && JsonString(row, "phase") == "approval_resume"
            && JsonString(row, "tool") == "helpdesk.add_reply").ShouldBe(1);
    }

    [Fact]
    public async Task Tenant_refund_cap_blocks_an_over_cap_refund_at_plan_time_with_pol_011()
    {
        await using var harness = new OrchestratorHarness(
            tenantSettingsJson: """{"classify_confidence_min":0.6,"approval_ttl_hours":24,"refund_max_amount":100}""");
        harness.EnqueueRefundScenario();

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-plan-cap");

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.AwaitingApproval.ShouldBeFalse();
        (await harness.ApprovalsAsync(result.ExecutionId)).ShouldBeEmpty();
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps.Single(step => step.Kind == ExecutionStepKinds.Finalize).Output.RootElement
            .GetProperty("reasonCode").GetString().ShouldBe("policy_blocked");
        var events = await AuditEventsAsync(harness, result.ExecutionId);
        events.ShouldContain(row => row.Action == "policy.decision"
            && JsonString(row, "phase") == "plan"
            && JsonString(row, "decision") == PolicyDecisions.Block
            && JsonRules(row).Contains(PolicyRuleIds.RefundCap));
    }

    [Fact]
    public async Task Lowered_tenant_cap_is_re_evaluated_and_blocks_on_approval_resume()
    {
        await using var harness = new OrchestratorHarness();
        var paused = await harness.StartRefundPausedAsync("corr-resume-cap");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        await harness.DecideAsync(approval.Id, "Approved", OrchestratorHarness.ApproverId);
        harness.TenantRow.Settings = JsonDocument.Parse(
            """{"classify_confidence_min":0.6,"approval_ttl_hours":24,"refund_max_amount":100}""");
        await harness.Db.SaveChangesAsync();

        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.AwaitingApproval.ShouldBeFalse();
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps.Single(step => step.Kind == ExecutionStepKinds.Finalize).Output.RootElement
            .GetProperty("reasonCode").GetString().ShouldBe("policy_blocked_on_resume");
        var events = await AuditEventsAsync(harness, paused.ExecutionId);
        events.ShouldContain(row => row.Action == "policy.decision"
            && JsonString(row, "phase") == "approval_resume"
            && JsonString(row, "tool") == "billing.issue_refund"
            && JsonString(row, "decision") == PolicyDecisions.Block
            && JsonRules(row).Contains(PolicyRuleIds.RefundCap));
    }

    [Fact]
    public async Task Auto_send_reply_executes_without_approval_when_all_conditions_hold()
    {
        await using var harness = new OrchestratorHarness(tenantSettingsJson: AutoSendOrderStatusSettings);
        harness.EnqueueOrderStatusScenario();

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-auto-send");

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        result.AwaitingApproval.ShouldBeFalse();
        (await harness.ApprovalsAsync(result.ExecutionId)).ShouldBeEmpty();
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_internal_note").ShouldBe(1);
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_reply").ShouldBe(1);
        var steps = await harness.StepsAsync(result.ExecutionId);
        var reply = steps.Single(step => step.Kind == ExecutionStepKinds.Reply);
        reply.Output.RootElement.GetProperty("decision").GetString().ShouldBe("AutoSend");
        var events = await AuditEventsAsync(harness, result.ExecutionId);
        events.ShouldContain(row => row.Action == "policy.decision"
            && JsonString(row, "phase") == "reply_stage"
            && JsonString(row, "tool") == "helpdesk.add_reply"
            && JsonString(row, "decision") == PolicyDecisions.Allow
            && JsonRules(row).SequenceEqual(new[] { PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend }));
    }

    [Fact]
    public async Task Auto_send_requires_reply_approval_when_the_plan_contains_an_approval_required_action()
    {
        const string settings =
            """{"classify_confidence_min":0.6,"approval_ttl_hours":24,"auto_send_replies":true,"auto_send_categories":["billing_refund"],"auto_send_confidence_min":0.85}""";
        await using var harness = new OrchestratorHarness(tenantSettingsJson: settings);
        var paused = await harness.StartRefundPausedAsync("corr-auto-send-gated-plan");
        var refundApproval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();

        await harness.DecideAsync(refundApproval.Id, "Approved", OrchestratorHarness.ApproverId);
        var replyWait = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        replyWait.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        var replyApproval = (await harness.ApprovalsAsync(paused.ExecutionId))
            .Where(row => row.ToolName == "helpdesk.add_reply").ShouldHaveSingleItem();
        replyApproval.PolicyRuleIds.ShouldBe([PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend]);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        var events = await AuditEventsAsync(harness, paused.ExecutionId);
        events.ShouldContain(row => row.Action == "policy.decision"
            && JsonString(row, "phase") == "reply_stage"
            && JsonString(row, "tool") == "helpdesk.add_reply"
            && JsonString(row, "decision") == PolicyDecisions.RequireApproval
            && JsonRules(row).SequenceEqual(new[] { PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend }));

        await harness.DecideAsync(replyApproval.Id, "Approved", OrchestratorHarness.ApproverId);
        var done = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);
        done.Status.ShouldBe(ExecutionStatuses.Succeeded);
        done.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_reply").ShouldBe(1);
    }

    [Fact]
    public async Task Tenant_policy_overrides_disable_auto_send_when_replies_flag_is_off()
    {
        const string settings =
            """{"classify_confidence_min":0.6,"approval_ttl_hours":24,"auto_send_replies":false,"auto_send_categories":["order_status"],"auto_send_confidence_min":0.85}""";
        await using var harness = new OrchestratorHarness(tenantSettingsJson: settings);
        harness.EnqueueOrderStatusScenario();

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-auto-send-off");

        result.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        var approval = (await harness.ApprovalsAsync(result.ExecutionId)).ShouldHaveSingleItem();
        approval.ToolName.ShouldBe("helpdesk.add_reply");
        approval.PolicyRuleIds.ShouldBe([PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend]);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
    }

    [Fact]
    public async Task Velocity_history_from_recent_audit_events_blocks_write_high_actions_with_pol_040()
    {
        await using var harness = new OrchestratorHarness();
        SeedToolExecuted(harness, harness.Time.GetUtcNow().AddHours(-3), "billing.issue_refund", "WriteHigh", "cust-1");
        SeedToolExecuted(harness, harness.Time.GetUtcNow().AddHours(-2), "billing.apply_credit", "WriteHigh", "cust-1");
        SeedToolExecuted(harness, harness.Time.GetUtcNow().AddHours(-1), "billing.issue_refund", "WriteHigh", "cust-1");
        harness.EnqueueRefundScenario();

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-velocity");

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        (await harness.ApprovalsAsync(result.ExecutionId)).ShouldBeEmpty();
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        var events = await AuditEventsAsync(harness, result.ExecutionId);
        events.ShouldContain(row => row.Action == "policy.decision"
            && JsonString(row, "phase") == "plan"
            && JsonString(row, "decision") == PolicyDecisions.Block
            && JsonRules(row).Contains(PolicyRuleIds.RefundVelocity));
    }

    [Fact]
    public async Task Velocity_history_outside_the_24_hour_window_and_other_customers_do_not_block()
    {
        await using var harness = new OrchestratorHarness();
        SeedToolExecuted(harness, harness.Time.GetUtcNow().AddHours(-25), "billing.issue_refund", "WriteHigh", "cust-1");
        SeedToolExecuted(harness, harness.Time.GetUtcNow().AddHours(-26), "billing.issue_refund", "WriteHigh", "cust-1");
        SeedToolExecuted(harness, harness.Time.GetUtcNow().AddHours(-1), "billing.issue_refund", "WriteHigh", "cust-1");
        SeedToolExecuted(harness, harness.Time.GetUtcNow().AddHours(-1), "billing.issue_refund", "WriteHigh", "cust-2");
        SeedToolExecuted(harness, harness.Time.GetUtcNow().AddHours(-1), "billing.issue_refund", "WriteHigh", "cust-2");
        SeedToolExecuted(harness, harness.Time.GetUtcNow().AddHours(-1), "billing.issue_refund", "WriteHigh", "cust-2");

        var paused = await harness.StartRefundPausedAsync("corr-velocity-window");

        paused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        approval.PolicyRuleIds.ShouldBe([PolicyRuleIds.WriteHighApproval]);
    }

    private static void SeedToolExecuted(OrchestratorHarness harness, DateTimeOffset occurredAt, string tool, string risk, string customerId)
    {
        harness.Db.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            TenantId = OrchestratorHarness.TenantId,
            OccurredAt = occurredAt,
            ActorType = "System",
            ActorId = "seeded-history",
            Action = "tool.executed",
            EntityType = "tool",
            EntityId = tool,
            CorrelationId = "seed-history",
            Summary = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                tool, status = "Succeeded", errorCode = (string?)null, phase = "tool_call", risk, customerId
            }))
        });
        harness.Db.SaveChanges();
    }

    private static async Task<List<AuditEvent>> AuditEventsAsync(OrchestratorHarness harness, Guid executionId) =>
        await harness.Db.AuditEvents.Where(row => row.ExecutionId == executionId).ToListAsync();

    private static string? JsonString(AuditEvent row, string propertyName) =>
        row.Summary.RootElement.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string[] JsonRules(AuditEvent row) =>
        row.Summary.RootElement.TryGetProperty("ruleIds", out var rules) && rules.ValueKind == JsonValueKind.Array
            ? rules.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray()
            : [];
}
