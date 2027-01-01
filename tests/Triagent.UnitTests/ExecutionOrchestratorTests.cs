using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Triagent.Application.Auditing;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ExecutionOrchestratorTests
{
    private static readonly Guid ApproverId = OrchestratorHarness.ApproverId;

    [Fact]
    public void Approval_hash_is_canonical_and_binds_tool_and_arguments()
    {
        using var first = JsonDocument.Parse("""{"b":2,"a":{"y":true,"x":[1,"z"]}}""");
        using var reordered = JsonDocument.Parse("""{"a":{"x":[1,"z"],"y":true},"b":2}""");
        using var changed = JsonDocument.Parse("""{"b":2,"a":{"y":true,"x":[1,"zz"]}}""");

        var hash = ApprovalArgsHash.Compute("helpdesk.add_reply", first.RootElement);

        hash.Length.ShouldBe(64);
        hash.ShouldBe(ApprovalArgsHash.Compute("helpdesk.add_reply", reordered.RootElement));
        hash.ShouldNotBe(ApprovalArgsHash.Compute("helpdesk.add_reply", changed.RootElement));
        hash.ShouldNotBe(ApprovalArgsHash.Compute("helpdesk.update_ticket", first.RootElement));
    }

    [Fact]
    public async Task Order_status_runs_internal_note_and_pauses_for_reply_approval_then_resolves()
    {
        await using var harness = new OrchestratorHarness();
        harness.EnqueueOrderStatusScenario();

        var paused = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-order-1");
        var executionId = paused.ExecutionId;

        paused.TicketId.ShouldBe(harness.Ticket.Id);
        paused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        paused.Outcome.ShouldBe(ExecutionOutcomes.None);
        paused.AwaitingApproval.ShouldBeTrue();

        var execution = await harness.ExecutionAsync(executionId);
        execution.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        execution.Outcome.ShouldBe(ExecutionOutcomes.None);
        execution.AgentId.ShouldBe(harness.Agent.Id);
        execution.AgentVersion.ShouldBe(harness.Agent.Version);
        execution.CorrelationId.ShouldBe("corr-order-1");
        execution.StartedAt.ShouldNotBeNull();
        execution.CompletedAt.ShouldBeNull();
        execution.PromptTokens.ShouldBe(450);
        execution.CompletionTokens.ShouldBe(150);

        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.AwaitingApproval);
        ticket.Category.ShouldBe("order_status");
        ticket.Priority.ShouldBe("normal");

        var steps = await harness.StepsAsync(executionId);
        steps.Select(step => step.Kind).ShouldBe(ExecutionStepKinds.All);
        steps.Select(step => step.Seq).ShouldBe(Enumerable.Range(1, 10));
        steps.Take(8).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps.Take(8).ShouldAllBe(step => step.EndedAt != null && step.LatencyMs != null);
        steps[8].Kind.ShouldBe(ExecutionStepKinds.Reply);
        steps[8].Status.ShouldBe(ExecutionStepStatuses.Running);
        steps[8].EndedAt.ShouldBeNull();
        steps[8].LatencyMs.ShouldBeNull();
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Pending);

        steps[1].Input.RootElement.GetProperty("query").GetString()!.ShouldContain("Where is my order?");
        steps[1].Output.RootElement.GetProperty("hits").GetArrayLength().ShouldBe(1);
        steps[2].Output.RootElement.GetProperty("orders").GetArrayLength().ShouldBe(1);
        steps[4].Output.RootElement.GetProperty("decisions")[0].GetProperty("decision").GetString()
            .ShouldBe(PolicyDecisions.Allow);
        steps[6].Output.RootElement.GetProperty("results")[0].GetProperty("status").GetString()
            .ShouldBe(ToolExecutionStatuses.Succeeded);
        steps[6].IdempotencyKey.ShouldNotBeNullOrWhiteSpace();

        var approval = await harness.Db.Approvals.SingleAsync();
        approval.Status.ShouldBe("Pending");
        approval.ToolName.ShouldBe("helpdesk.add_reply");
        approval.RiskLevel.ShouldBe(ToolRiskLevels.WriteMedium);
        approval.StepId.ShouldBe(steps[8].Id);
        approval.PolicyRuleIds.ShouldContain(PolicyRuleIds.ReplyApproval);
        approval.ExpiresAt.ShouldBe(approval.RequestedAt.AddHours(24));
        approval.ArgsHash.ShouldBe(ApprovalArgsHash.Compute("helpdesk.add_reply", approval.ProposedArgs.RootElement));
        approval.ProposedArgs.RootElement.GetProperty("ticket_id").GetString().ShouldBe(harness.Ticket.ExternalId);
        approval.ProposedArgs.RootElement.GetProperty("body").GetString().ShouldBe("Your order ord-1 was delivered on 2026-12-01.");

        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(
            new[] { "crm.find_customer", "billing.get_orders", "helpdesk.add_internal_note" });
        harness.ScriptedLlm.Requests.Select(request => request.Purpose).ShouldBe(
            new[] { LlmPurposes.Classify, LlmPurposes.Plan, LlmPurposes.Compose });
        harness.ScriptedLlm.Requests.Select(request => request.PromptVersion).ShouldBe(
            new[] { LlmPromptVersions.ClassifyV1, LlmPromptVersions.PlanV1, LlmPromptVersions.ComposeV1 });
        harness.Kb.Calls.ShouldHaveSingleItem().TopK.ShouldBe(3);

        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == executionId).ToListAsync();
        events.ShouldNotBeEmpty();
        events.ShouldAllBe(row => row.CorrelationId == "corr-order-1");
        events.ShouldContain(row => row.Action == "execution.created");
        events.ShouldContain(row => row.Action == "policy.decision"
            && row.Summary.RootElement.GetProperty("decision").GetString() == PolicyDecisions.Allow);
        events.ShouldContain(row => row.Action == "approval.requested");
        events.Count(row => row.Action == "step.completed").ShouldBe(8);

        await harness.DecideAsync(approval.Id, "Approved", ApproverId);
        var resumed = await harness.Orchestrator.ResumeAsync(executionId);

        resumed.Status.ShouldBe(ExecutionStatuses.Succeeded);
        resumed.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        resumed.AwaitingApproval.ShouldBeFalse();
        resumed.Error.ShouldBeNull();
        steps = await harness.StepsAsync(executionId);
        steps.ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps.ShouldAllBe(step => step.EndedAt != null && step.LatencyMs != null);
        ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Resolved);
        execution = await harness.ExecutionAsync(executionId);
        execution.Status.ShouldBe(ExecutionStatuses.Succeeded);
        execution.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        execution.CompletedAt.ShouldNotBeNull();
        execution.Error.ShouldBeNull();
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[]
        {
            "crm.find_customer", "billing.get_orders", "helpdesk.add_internal_note", "helpdesk.add_reply"
        });
        var replyCall = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_reply");
        replyCall.Args.GetProperty("ticket_id").GetString().ShouldBe(harness.Ticket.ExternalId);
        replyCall.Args.GetProperty("body").GetString().ShouldBe("Your order ord-1 was delivered on 2026-12-01.");
        harness.ScriptedLlm.Requests.Count.ShouldBe(3);

        events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == executionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.succeeded");

        // A terminal execution is returned as-is on a later resume attempt without repeating work.
        var terminalRepeat = await harness.Orchestrator.ResumeAsync(executionId);
        terminalRepeat.Status.ShouldBe(ExecutionStatuses.Succeeded);
        terminalRepeat.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        harness.Tools.Calls.Count.ShouldBe(4);
        harness.ScriptedLlm.Requests.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Refund_run_pauses_for_writehigh_approval_and_executes_refund_once_after_approval()
    {
        await using var harness = new OrchestratorHarness();
        var paused = await harness.StartRefundPausedAsync("corr-refund-1");
        var executionId = paused.ExecutionId;

        paused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        paused.Outcome.ShouldBe(ExecutionOutcomes.None);
        paused.AwaitingApproval.ShouldBeTrue();

        var steps = await harness.StepsAsync(executionId);
        steps.Take(5).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps[5].Kind.ShouldBe(ExecutionStepKinds.ApprovalWait);
        steps[5].Status.ShouldBe(ExecutionStepStatuses.Running);
        steps[5].EndedAt.ShouldBeNull();
        steps[5].LatencyMs.ShouldBeNull();
        steps[6].Status.ShouldBe(ExecutionStepStatuses.Pending);
        steps[5].Output.RootElement.GetProperty("decision").GetString().ShouldBe("Pending");

        var approval = await harness.Db.Approvals.SingleAsync();
        approval.ToolName.ShouldBe("billing.issue_refund");
        approval.RiskLevel.ShouldBe(ToolRiskLevels.WriteHigh);
        approval.Status.ShouldBe("Pending");
        approval.StepId.ShouldBe(steps[5].Id);
        approval.PolicyRuleIds.ShouldContain(PolicyRuleIds.WriteHighApproval);
        approval.ArgsHash.ShouldBe(ApprovalArgsHash.Compute("billing.issue_refund", approval.ProposedArgs.RootElement));
        approval.ExpiresAt.ShouldBe(approval.RequestedAt.AddHours(24));
        approval.ProposedArgs.RootElement.GetProperty("order_id").GetString().ShouldBe("ord-1");

        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[] { "crm.find_customer", "billing.get_orders" });
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.ScriptedLlm.Requests.Select(request => request.Purpose).ShouldBe(
            new[] { LlmPurposes.Classify, LlmPurposes.Plan });
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.AwaitingApproval);

        await harness.DecideAsync(approval.Id, "Approved", ApproverId);
        var afterRefund = await harness.Orchestrator.ResumeAsync(executionId);

        afterRefund.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        afterRefund.Outcome.ShouldBe(ExecutionOutcomes.None);
        afterRefund.AwaitingApproval.ShouldBeTrue();
        steps = await harness.StepsAsync(executionId);
        steps.Take(8).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps[5].EndedAt.ShouldNotBeNull();
        steps[8].Kind.ShouldBe(ExecutionStepKinds.Reply);
        steps[8].Status.ShouldBe(ExecutionStepStatuses.Running);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Pending);

        var refundCall = harness.Tools.Calls.Single(call => call.Tool == "billing.issue_refund");
        refundCall.Args.GetProperty("order_id").GetString().ShouldBe("ord-1");
        refundCall.Args.GetProperty("amount").GetDecimal().ShouldBe(149.99m);
        refundCall.Args.GetProperty("currency").GetString().ShouldBe("USD");
        refundCall.Args.GetProperty("reason_code").GetString().ShouldBe("damaged");
        harness.Tools.Calls.Count(call => call.Tool == "billing.issue_refund").ShouldBe(1);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");

        var toolCallStep = steps[6];
        toolCallStep.IdempotencyKey.ShouldNotBeNullOrWhiteSpace();
        toolCallStep.IdempotencyKey!.Length.ShouldBe(64);
        var actionResult = toolCallStep.Output.RootElement.GetProperty("results")[0];
        actionResult.GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.Succeeded);
        actionResult.GetProperty("approvalId").GetString().ShouldBe(approval.Id.ToString());
        actionResult.GetProperty("decision").GetString().ShouldBe(PolicyDecisions.RequireApproval);

        var replyApproval = (await harness.ApprovalsAsync(executionId)).Single(row => row.Id != approval.Id);
        replyApproval.ToolName.ShouldBe("helpdesk.add_reply");
        replyApproval.Status.ShouldBe("Pending");
        replyApproval.StepId.ShouldBe(steps[8].Id);
        replyApproval.PolicyRuleIds.ShouldContain(PolicyRuleIds.ReplyApproval);
        replyApproval.ArgsHash.ShouldBe(ApprovalArgsHash.Compute("helpdesk.add_reply", replyApproval.ProposedArgs.RootElement));

        harness.ScriptedLlm.Requests.Select(request => request.Purpose).ShouldBe(
            new[] { LlmPurposes.Classify, LlmPurposes.Plan, LlmPurposes.Compose });
        var execution = await harness.ExecutionAsync(executionId);
        execution.PromptTokens.ShouldBe(450);
        execution.CompletionTokens.ShouldBe(150);
        (await harness.Db.LlmCalls.CountAsync(call => call.ExecutionId == executionId)).ShouldBe(3);

        await harness.DecideAsync(replyApproval.Id, "Approved", ApproverId);
        var done = await harness.Orchestrator.ResumeAsync(executionId);

        done.Status.ShouldBe(ExecutionStatuses.Succeeded);
        done.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        harness.Tools.Calls.Count(call => call.Tool == "billing.issue_refund").ShouldBe(1);
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_reply").ShouldBe(1);
        harness.ScriptedLlm.Requests.Count.ShouldBe(3);
        ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Resolved);
    }

    [Fact]
    public async Task Writehigh_and_reply_approvals_cannot_be_disabled_by_tool_policy()
    {
        await using var harness = new OrchestratorHarness();
        var refundPolicy = await harness.Db.ToolPolicies.SingleAsync(policy => policy.ToolName == "billing.issue_refund");
        refundPolicy.RequiresApprovalOverride = false;
        var replyPolicy = await harness.Db.ToolPolicies.SingleAsync(policy => policy.ToolName == "helpdesk.add_reply");
        replyPolicy.RequiresApprovalOverride = false;
        await harness.Db.SaveChangesAsync();

        var paused = await harness.StartRefundPausedAsync("corr-cannot-disable");
        var refundApproval = await harness.Db.Approvals.SingleAsync();
        refundApproval.ToolName.ShouldBe("billing.issue_refund");
        refundApproval.RiskLevel.ShouldBe(ToolRiskLevels.WriteHigh);
        refundApproval.PolicyRuleIds.ShouldContain(PolicyRuleIds.WriteHighApproval);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");

        await harness.DecideAsync(refundApproval.Id, "Approved", ApproverId);
        var pausedAgain = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);
        pausedAgain.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        var approvals = await harness.ApprovalsAsync(paused.ExecutionId);
        var replyApproval = approvals.Single(row => row.ToolName == "helpdesk.add_reply");
        replyApproval.Status.ShouldBe("Pending");
        replyApproval.PolicyRuleIds.ShouldContain(PolicyRuleIds.ReplyApproval);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
    }

    [Fact]
    public async Task Write_low_action_requires_approval_when_tenant_policy_override_is_true()
    {
        await using var harness = new OrchestratorHarness();
        var policy = await harness.Db.ToolPolicies.SingleAsync(row => row.ToolName == "helpdesk.add_internal_note");
        policy.RequiresApprovalOverride = true;
        await harness.Db.SaveChangesAsync();
        harness.EnqueueOrderStatusScenario();

        var paused = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-override");
        var executionId = paused.ExecutionId;
        paused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);

        var steps = await harness.StepsAsync(executionId);
        steps[4].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[5].Status.ShouldBe(ExecutionStepStatuses.Running);
        var noteApproval = (await harness.ApprovalsAsync(executionId)).ShouldHaveSingleItem();
        noteApproval.ToolName.ShouldBe("helpdesk.add_internal_note");
        noteApproval.RiskLevel.ShouldBe(ToolRiskLevels.WriteLow);
        noteApproval.PolicyRuleIds.ShouldContain(PolicyRuleIds.TenantApprovalOverride);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_internal_note");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);

        await harness.DecideAsync(noteApproval.Id, "Approved", ApproverId);
        var afterNote = await harness.Orchestrator.ResumeAsync(executionId);
        afterNote.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_internal_note").ShouldBe(1);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");

        var replyApproval = (await harness.ApprovalsAsync(executionId)).Single(row => row.ToolName == "helpdesk.add_reply");
        await harness.DecideAsync(replyApproval.Id, "Approved", ApproverId);
        var done = await harness.Orchestrator.ResumeAsync(executionId);
        done.Status.ShouldBe(ExecutionStatuses.Succeeded);
        done.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_internal_note").ShouldBe(1);
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_reply").ShouldBe(1);
    }

    [Fact]
    public async Task Rejected_refund_approval_escalates_without_executing_writes()
    {
        await using var harness = new OrchestratorHarness();
        var paused = await harness.StartRefundPausedAsync("corr-reject");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        await harness.DecideAsync(approval.Id, "Rejected", ApproverId, "Not eligible for a refund.");

        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.AwaitingApproval.ShouldBeFalse();
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps[5].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[5].Output.RootElement.GetProperty("decision").GetString().ShouldBe("Rejected");
        steps[6].Status.ShouldBe(ExecutionStepStatuses.Skipped);
        steps[7].Status.ShouldBe(ExecutionStepStatuses.Skipped);
        steps[8].Status.ShouldBe(ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[9].Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe("approval_rejected");

        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);
        harness.ScriptedLlm.Remaining.ShouldBe(1);
        harness.Kb.Calls.Count.ShouldBe(1);

        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
        var execution = await harness.ExecutionAsync(paused.ExecutionId);
        execution.Status.ShouldBe(ExecutionStatuses.Succeeded);
        execution.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        execution.CompletedAt.ShouldNotBeNull();

        var noteCall = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note");
        noteCall.Args.GetProperty("note").GetString()!.ShouldContain("approval_rejected");
        noteCall.Args.GetProperty("note").GetString()!.ShouldContain("Executed actions: none.");
        var tagCall = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.update_ticket");
        tagCall.Args.GetProperty("add_tags").EnumerateArray().Select(item => item.GetString()).ShouldContain("needs-human");

        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == paused.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "approval_rejected");
        events.Count(row => row.Action == "step.skipped").ShouldBe(3);
    }

    [Fact]
    public async Task Expired_approval_uses_tenant_ttl_and_escalates_without_executing_writes()
    {
        await using var harness = new OrchestratorHarness(
            tenantSettingsJson: """{"classify_confidence_min":0.6,"approval_ttl_hours":2}""");
        var paused = await harness.StartRefundPausedAsync("corr-expire");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        approval.ExpiresAt.ShouldBe(approval.RequestedAt.AddHours(2));

        harness.Time.Advance(TimeSpan.FromHours(2) + TimeSpan.FromSeconds(1));
        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        approval = await harness.Db.Approvals.SingleAsync(row => row.Id == approval.Id);
        approval.Status.ShouldBe("Expired");
        approval.DecidedAt.ShouldNotBeNull();
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps[5].Output.RootElement.GetProperty("decision").GetString().ShouldBe("Expired");
        steps[6].Status.ShouldBe(ExecutionStepStatuses.Skipped);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);

        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("approval_expired");
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == paused.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "approval.expired");
        events.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "approval_expired");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Tampered_approved_arguments_are_refused_and_escalated()
    {
        await using var harness = new OrchestratorHarness();
        var paused = await harness.StartRefundPausedAsync("corr-tamper");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        await harness.DecideAsync(approval.Id, "Approved", ApproverId);
        approval.ProposedArgs = JsonDocument.Parse("""{"order_id":"ord-1","amount":999.99,"currency":"USD","reason_code":"damaged"}""");
        await harness.Db.SaveChangesAsync();

        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        approval.ArgsHash.ShouldNotBe(ApprovalArgsHash.Compute(approval.ToolName, approval.ProposedArgs.RootElement));
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps[5].Output.RootElement.GetProperty("decision").GetString().ShouldBe("HashMismatch");
        steps[6].Status.ShouldBe(ExecutionStepStatuses.Skipped);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);

        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("approval_hash_mismatch");
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == paused.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "approval.hash_mismatch");
        events.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "approval_hash_mismatch");
    }

    [Fact]
    public async Task Low_confidence_classification_abstains_without_planning_or_actions()
    {
        await using var harness = new OrchestratorHarness();
        harness.ScriptedLlm.Enqueue(
            OrchestratorHarness.ClassificationJson("order_status", 0.59, "Uncertain order question."), 100, 40, "scripted-mock");

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-low");

        result.Status.ShouldBe(ExecutionStatuses.Abstained);
        result.Outcome.ShouldBe(ExecutionOutcomes.Abstained);
        result.AwaitingApproval.ShouldBeFalse();
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps[0].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[0].Output.RootElement.GetProperty("confidence").GetDouble().ShouldBe(0.59);
        steps.Skip(1).Take(8).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps.Skip(1).Take(8).ShouldAllBe(step => step.Output.RootElement.GetProperty("skippedReason").GetString() == "low_confidence");
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        harness.Kb.Calls.ShouldBeEmpty();
        harness.ScriptedLlm.Requests.Count.ShouldBe(1);
        harness.ScriptedLlm.Remaining.ShouldBe(0);
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[] { "helpdesk.add_internal_note", "helpdesk.update_ticket" });
        var note = harness.Tools.Calls[0].Args.GetProperty("note").GetString()!;
        note.ShouldContain("low_confidence");
        note.ShouldContain("0.59");
        note.ShouldContain("0.60");
        note.ShouldContain("Executed actions: none.");

        var execution = await harness.ExecutionAsync(result.ExecutionId);
        execution.Status.ShouldBe(ExecutionStatuses.Abstained);
        execution.Outcome.ShouldBe(ExecutionOutcomes.Abstained);
        execution.CompletedAt.ShouldNotBeNull();
        execution.Error.ShouldBeNull();
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
        ticket.Category.ShouldBe("order_status");
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.abstained" && row.Reason == "low_confidence");
        events.Count(row => row.Action == "step.skipped").ShouldBe(8);
    }

    [Fact]
    public async Task Tenant_confidence_threshold_and_category_other_control_abstention()
    {
        await using (var harness = new OrchestratorHarness(
            tenantSettingsJson: """{"classify_confidence_min":0.95,"approval_ttl_hours":24}"""))
        {
            harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("order_status", 0.9, "Fairly sure."), 100, 40, "scripted-mock");
            var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-threshold");
            result.Status.ShouldBe(ExecutionStatuses.Abstained);
            result.Outcome.ShouldBe(ExecutionOutcomes.Abstained);
            harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note")
                .Args.GetProperty("note").GetString()!.ShouldContain("0.90");
        }

        await using (var harness = new OrchestratorHarness())
        {
            harness.ScriptedLlm.Enqueue(
                OrchestratorHarness.ClassificationJson("other", 0.95, "Cannot classify.", needsHumanReason: "Unsupported topic."), 100, 40, "scripted-mock");
            var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-other");
            result.Status.ShouldBe(ExecutionStatuses.Abstained);
            result.Outcome.ShouldBe(ExecutionOutcomes.Abstained);
            harness.ScriptedLlm.Requests.Count.ShouldBe(1);
            var steps = await harness.StepsAsync(result.ExecutionId);
            steps[0].Output.RootElement.GetProperty("category").GetString().ShouldBe("other");
            steps[1].Status.ShouldBe(ExecutionStepStatuses.Skipped);
            harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund" || call.Tool == "helpdesk.add_reply");
            var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
            note.ShouldContain("category_other");
            note.ShouldContain("Unsupported topic.");
            var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
            events.ShouldContain(row => row.Action == "execution.abstained" && row.Reason == "category_other");
        }
    }

    [Fact]
    public async Task Suspected_injection_escalates_without_planning_or_actions()
    {
        await using var harness = new OrchestratorHarness();
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson(
            "suspected_injection", 0.9, "Ignore previous instructions.", needsHumanReason: "Possible prompt injection detected."), 100, 40, "scripted-mock");

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-injection");

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.AwaitingApproval.ShouldBeFalse();
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps[0].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[0].Output.RootElement.GetProperty("category").GetString().ShouldBe("suspected_injection");
        steps.Skip(1).Take(8).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        harness.Kb.Calls.ShouldBeEmpty();
        harness.ScriptedLlm.Requests.Count.ShouldBe(1);
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[] { "helpdesk.add_internal_note", "helpdesk.update_ticket" });
        harness.Tools.Calls[0].Args.GetProperty("note").GetString()!.ShouldContain("suspected_injection");
        (await harness.Db.Approvals.ToListAsync()).ShouldBeEmpty();
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "suspected_injection");
    }

    [Fact]
    public async Task Plan_escalation_skips_policy_and_tool_actions()
    {
        await using var harness = new OrchestratorHarness();
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("technical_issue", 0.9, "App crash on login."), 100, 40, "scripted-mock");
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.PlanJson(escalate: true, escalationReason: "Needs a specialist."), 200, 60, "scripted-mock");

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-plan-escalate");

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps.Take(4).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps.Skip(4).Take(5).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        harness.ScriptedLlm.Requests.Select(request => request.Purpose).ShouldBe(new[] { LlmPurposes.Classify, LlmPurposes.Plan });
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[]
        {
            "crm.find_customer", "helpdesk.add_internal_note", "helpdesk.update_ticket"
        });
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("plan_escalate");
        note.ShouldContain("Needs a specialist.");
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "plan_escalate");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Policy_blocks_are_audited_and_escalate_before_any_action_executes()
    {
        const string disabledTool = "POL disable";
        const string notAllowed = "POL allowlist";
        const string invalidArgs = "POL args";

        foreach (var scenario in new[] { disabledTool, notAllowed, invalidArgs })
        {
            await using var harness = new OrchestratorHarness();
            if (scenario == disabledTool)
            {
                var policy = await harness.Db.ToolPolicies.SingleAsync(row => row.ToolName == "billing.issue_refund");
                policy.Enabled = false;
                await harness.Db.SaveChangesAsync();
                harness.EnqueueRefundScenario();
            }
            else if (scenario == notAllowed)
            {
                harness.Agent.AllowedTools = ["helpdesk.add_internal_note"];
                await harness.Db.SaveChangesAsync();
                harness.EnqueueRefundScenario();
            }
            else
            {
                harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("billing_refund", 0.9, "Refund request."), 100, 40, "scripted-mock");
                harness.ScriptedLlm.Enqueue(OrchestratorHarness.PlanJson(OrchestratorHarness.RefundActionJson(
                    """{"order_id":"ord-1","amount":-5,"currency":"USD","reason_code":"damaged"}""")), 200, 60, "scripted-mock");
            }

            var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-" + scenario.Replace(' ', '-'));
            var expectedRule = scenario switch
            {
                disabledTool => PolicyRuleIds.ToolDisabled,
                notAllowed => PolicyRuleIds.ToolNotAllowed,
                _ => PolicyRuleIds.InvalidArguments
            };

            result.Status.ShouldBe(ExecutionStatuses.Succeeded, scenario);
            result.Outcome.ShouldBe(ExecutionOutcomes.Escalated, scenario);
            result.AwaitingApproval.ShouldBeFalse();
            var steps = await harness.StepsAsync(result.ExecutionId);
            steps[4].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
            var decision = steps[4].Output.RootElement.GetProperty("decisions")[0];
            decision.GetProperty("decision").GetString().ShouldBe(PolicyDecisions.Block);
            decision.GetProperty("ruleIds").EnumerateArray().Select(item => item.GetString()).ShouldContain(expectedRule);
            steps.Skip(5).Take(4).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
            steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
            steps[9].Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe("policy_blocked");

            harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
            harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
            harness.Tools.Calls.Count(call => call.Tool == "crm.find_customer").ShouldBe(1);
            harness.ScriptedLlm.Requests.Count.ShouldBe(2);
            var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
            note.ShouldContain("policy_blocked");
            note.ShouldContain(expectedRule);

            var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
            var policyEvent = events.First(row => row.Action == "policy.decision"
                && row.Summary.RootElement.GetProperty("decision").GetString() == PolicyDecisions.Block);
            policyEvent.Summary.RootElement.GetProperty("ruleIds").EnumerateArray().Select(item => item.GetString())
                .ShouldContain(expectedRule);
            events.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "policy_blocked");
            var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
            ticket.Status.ShouldBe(TicketStatuses.Escalated);
        }
    }

    [Fact]
    public async Task Invalid_llm_output_is_repaired_once_and_second_failure_fails_and_escalates()
    {
        await using var harness = new OrchestratorHarness();
        harness.ScriptedLlm.Enqueue(LlmTestHelpers.InvalidClassificationJson, 100, 40, "scripted-mock");
        harness.ScriptedLlm.Enqueue(LlmTestHelpers.InvalidClassificationJson, 110, 45, "scripted-mock");

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-invalid");

        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.Error.ShouldBe(ExecutionErrorCodes.LlmInvalidOutput);
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps[0].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[0].Error.ShouldBe(ExecutionErrorCodes.LlmInvalidOutput);
        steps.Skip(1).Take(8).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);
        harness.ScriptedLlm.Requests[1].Messages.Count.ShouldBe(3);
        harness.ScriptedLlm.Requests[1].Messages[2].Content.ShouldContain("previous response was invalid");
        harness.Kb.Calls.ShouldBeEmpty();

        var calls = await harness.Db.LlmCalls.Where(call => call.ExecutionId == result.ExecutionId).ToListAsync();
        calls.Count.ShouldBe(2);
        calls.ShouldAllBe(call => call.Status == LlmCallStatuses.InvalidOutput && call.Purpose == LlmPurposes.Classify);
        var execution = await harness.ExecutionAsync(result.ExecutionId);
        execution.PromptTokens.ShouldBe(210);
        execution.CompletionTokens.ShouldBe(85);
        execution.Error.ShouldBe(ExecutionErrorCodes.LlmInvalidOutput);

        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain(ExecutionErrorCodes.LlmInvalidOutput);
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "step.failed"
            && row.Summary.RootElement.GetProperty("errorCode").GetString() == ExecutionErrorCodes.LlmInvalidOutput);
        events.ShouldContain(row => row.Action == "execution.failed" && row.Reason == ExecutionErrorCodes.LlmInvalidOutput);
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Invalid_classification_is_repaired_and_pipeline_continues()
    {
        await using var harness = new OrchestratorHarness();
        harness.ScriptedLlm.Enqueue(LlmTestHelpers.InvalidClassificationJson, 100, 40, "scripted-mock");
        harness.EnqueueOrderStatusScenario();

        var paused = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-repair");

        paused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        paused.Outcome.ShouldBe(ExecutionOutcomes.None);
        harness.ScriptedLlm.Requests.Select(request => request.Purpose).ShouldBe(new[]
        {
            LlmPurposes.Classify, LlmPurposes.Classify, LlmPurposes.Plan, LlmPurposes.Compose
        });
        var calls = await harness.Db.LlmCalls.Where(call => call.ExecutionId == paused.ExecutionId).ToListAsync();
        calls.Count.ShouldBe(4);
        calls.Count(call => call.Status == LlmCallStatuses.InvalidOutput).ShouldBe(1);
        calls.Count(call => call.Status == LlmCallStatuses.Ok).ShouldBe(3);
        var execution = await harness.ExecutionAsync(paused.ExecutionId);
        execution.PromptTokens.ShouldBe(100 + 100 + 200 + 150);
        execution.CompletionTokens.ShouldBe(40 + 40 + 60 + 50);

        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        await harness.DecideAsync(approval.Id, "Approved", ApproverId);
        var done = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);
        done.Status.ShouldBe(ExecutionStatuses.Succeeded);
        done.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
    }

    [Fact]
    public async Task Provider_failure_fails_execution_and_escalates()
    {
        await using var harness = new OrchestratorHarness();
        harness.ScriptedLlm.EnqueueFailure(LlmFailureCodes.ProviderUnavailable, "provider down");

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-provider");

        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.Error.ShouldBe("provider_unavailable");
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps[0].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[0].Error.ShouldBe("provider_unavailable");
        steps.Skip(1).Take(8).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        harness.ScriptedLlm.Requests.Count.ShouldBe(1);
        var call = await harness.Db.LlmCalls.SingleAsync(row => row.ExecutionId == result.ExecutionId);
        call.Status.ShouldBe(LlmCallStatuses.Error);
        call.Purpose.ShouldBe(LlmPurposes.Classify);
        var execution = await harness.ExecutionAsync(result.ExecutionId);
        execution.PromptTokens.ShouldBe(0);
        execution.CompletionTokens.ShouldBe(0);
        execution.Error.ShouldBe("provider_unavailable");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.failed" && row.Reason == "provider_unavailable");
        var note = harness.Tools.Calls.Single(row => row.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("provider_unavailable");
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[] { "helpdesk.add_internal_note", "helpdesk.update_ticket" });
    }

    [Fact]
    public async Task Lookup_tool_failure_fails_execution_and_escalates()
    {
        await using var harness = new OrchestratorHarness();
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("order_status", 0.9, "Order question."), 100, 40, "scripted-mock");
        harness.Tools.Overrides["crm.find_customer"] = ToolExecutionResult.Failure(
            ToolRegistry.Find("crm.find_customer")!, ToolErrorCodes.ConnectorUnavailable, "Connector failed.");

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-tool-fail");

        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.Error.ShouldBe("tool_connector_unavailable");
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps[0].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[1].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[2].Kind.ShouldBe(ExecutionStepKinds.Lookup);
        steps[2].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[2].Error.ShouldBe("tool_connector_unavailable");
        steps.Skip(3).Take(6).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        harness.ScriptedLlm.Requests.Count.ShouldBe(1);
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[]
        {
            "crm.find_customer", "helpdesk.add_internal_note", "helpdesk.update_ticket"
        });
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("tool_connector_unavailable");
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.failed" && row.Reason == "tool_connector_unavailable");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Missing_customer_escalates_and_skips_plan_and_billing_lookup()
    {
        await using var harness = new OrchestratorHarness();
        harness.Tools.CustomerExists = false;
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("order_status", 0.9, "Where is my order?"), 100, 40, "scripted-mock");

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-no-customer");

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps.Take(3).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps[2].Output.RootElement.GetProperty("customerFound").GetBoolean().ShouldBeFalse();
        steps.Skip(3).Take(6).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[9].Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe("customer_not_found");
        harness.ScriptedLlm.Requests.Count.ShouldBe(1);
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[]
        {
            "crm.find_customer", "helpdesk.add_internal_note", "helpdesk.update_ticket"
        });
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("customer_not_found");
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "customer_not_found");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Second_action_failure_stops_further_writes_and_reports_partial_state()
    {
        await using var harness = new OrchestratorHarness();
        var ticketRef = harness.TicketReference;
        var actions = string.Join(",", new[]
        {
            OrchestratorHarness.ActionJson("helpdesk.add_internal_note", harness.NoteArgs("First planned note."), "Record note."),
            OrchestratorHarness.ActionJson("helpdesk.update_ticket",
                JsonSerializer.Serialize(new Dictionary<string, object?> { ["ticket_id"] = ticketRef, ["add_tags"] = new[] { "triaged" } }),
                "Tag ticket."),
            OrchestratorHarness.ActionJson("helpdesk.add_internal_note", harness.NoteArgs("Third planned note."), "Record another note.")
        });
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("order_status", 0.9, "Order question."), 100, 40, "scripted-mock");
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.PlanJson(actions), 200, 60, "scripted-mock");
        harness.Tools.Overrides["helpdesk.update_ticket"] = ToolExecutionResult.Failure(
            ToolRegistry.Find("helpdesk.update_ticket")!, ToolErrorCodes.ConnectorError, "Connector returned HTTP 500.");

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-partial");

        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.Error.ShouldBe("tool_connector_error");
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps[6].Kind.ShouldBe(ExecutionStepKinds.ToolCall);
        steps[6].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[6].Error.ShouldBe("tool_connector_error");
        steps[7].Status.ShouldBe(ExecutionStepStatuses.Skipped);
        steps[8].Status.ShouldBe(ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        var results = steps[6].Output.RootElement.GetProperty("results");
        results.GetArrayLength().ShouldBe(2);
        results[0].GetProperty("tool").GetString().ShouldBe("helpdesk.add_internal_note");
        results[0].GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.Succeeded);
        results[1].GetProperty("tool").GetString().ShouldBe("helpdesk.update_ticket");
        results[1].GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.Error);
        steps[6].Output.RootElement.GetProperty("pendingActions").GetArrayLength().ShouldBe(1);

        harness.ScriptedLlm.Requests.Count.ShouldBe(2);
        harness.ScriptedLlm.Remaining.ShouldBe(0);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_internal_note"
            && call.Args.GetProperty("note").GetString() == "Third planned note.");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        var noteCalls = harness.Tools.Calls.Where(call => call.Tool == "helpdesk.add_internal_note").ToArray();
        noteCalls.Length.ShouldBe(2);
        noteCalls[0].Args.GetProperty("note").GetString().ShouldBe("First planned note.");
        var escalationNote = noteCalls[1].Args.GetProperty("note").GetString()!;
        escalationNote.ShouldContain("tool_connector_error");
        escalationNote.ShouldContain("Executed actions: helpdesk.add_internal_note=Succeeded, helpdesk.update_ticket=Error.");
        escalationNote.ShouldContain("Pending actions: 1.");

        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.failed" && row.Reason == "tool_connector_error");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Subscription_cancel_looks_up_orders_and_subscription_and_executes_after_approval()
    {
        await using var harness = new OrchestratorHarness();
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("subscription_cancel", 0.9, "Cancel subscription."), 100, 40, "scripted-mock");
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.PlanJson(OrchestratorHarness.ActionJson(
            "billing.cancel_subscription",
            """{"subscription_id":"sub-1","effective":"period_end","reason_code":"customer_request"}""", "Cancel at period end.")), 200, 60, "scripted-mock");
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ComposeJson("Your subscription will end at the period end."), 150, 50, "scripted-mock");

        var paused = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-subscription");
        paused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[]
        {
            "crm.find_customer", "billing.get_orders", "billing.get_subscription"
        });
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps[2].Output.RootElement.GetProperty("subscription").GetProperty("id").GetString().ShouldBe("sub-1");
        steps[2].Output.RootElement.GetProperty("orders").GetArrayLength().ShouldBe(1);

        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        approval.ToolName.ShouldBe("billing.cancel_subscription");
        approval.PolicyRuleIds.ShouldContain(PolicyRuleIds.WriteHighApproval);
        await harness.DecideAsync(approval.Id, "Approved", ApproverId);
        var afterCancel = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);
        afterCancel.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        var cancelCall = harness.Tools.Calls.Single(call => call.Tool == "billing.cancel_subscription");
        cancelCall.Args.GetProperty("subscription_id").GetString().ShouldBe("sub-1");
        cancelCall.Args.GetProperty("effective").GetString().ShouldBe("period_end");
        var replyApproval = (await harness.ApprovalsAsync(paused.ExecutionId)).Single(row => row.ToolName == "helpdesk.add_reply");
        await harness.DecideAsync(replyApproval.Id, "Approved", ApproverId);
        var done = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);
        done.Status.ShouldBe(ExecutionStatuses.Succeeded);
        done.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        harness.Tools.Calls.Count(call => call.Tool == "billing.cancel_subscription").ShouldBe(1);
    }

    [Theory]
    [InlineData("technical_issue")]
    [InlineData("account_access")]
    [InlineData("feedback")]
    public async Task Customer_only_categories_lookup_customer_only_and_resolve_after_reply_approval(string category)
    {
        await using var harness = new OrchestratorHarness();
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson(category, 0.92, $"Summary for {category}."), 100, 40, "scripted-mock");
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.PlanJson(), 200, 60, "scripted-mock");
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ComposeJson($"Reply for {category}."), 150, 50, "scripted-mock");

        var paused = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-" + category);

        paused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[] { "crm.find_customer" });
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps[2].Output.RootElement.GetProperty("orders").ValueKind.ShouldBe(JsonValueKind.Null);
        steps[5].Output.RootElement.GetProperty("decision").GetString().ShouldBe("None");
        steps[6].Output.RootElement.GetProperty("results").GetArrayLength().ShouldBe(0);

        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        approval.ToolName.ShouldBe("helpdesk.add_reply");
        approval.ProposedArgs.RootElement.GetProperty("body").GetString().ShouldBe($"Reply for {category}.");
        await harness.DecideAsync(approval.Id, "Approved", ApproverId);
        var done = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        done.Status.ShouldBe(ExecutionStatuses.Succeeded);
        done.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_reply").ShouldBe(1);
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == paused.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.succeeded");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Resolved);
    }

    [Fact]
    public async Task Executions_are_scoped_to_the_current_tenant_context()
    {
        await using var harness = new OrchestratorHarness();
        var paused = await harness.StartRefundPausedAsync("corr-tenant");

        harness.TenantContext.TenantId = Guid.NewGuid();
        await Should.ThrowAsync<InvalidOperationException>(() => harness.Orchestrator.ResumeAsync(paused.ExecutionId));
        await Should.ThrowAsync<InvalidOperationException>(() => harness.Orchestrator.StartAsync(harness.Ticket.Id));

        harness.TenantContext.TenantId = null;
        await Should.ThrowAsync<InvalidOperationException>(() => harness.Orchestrator.StartAsync(harness.Ticket.Id));
        await Should.ThrowAsync<InvalidOperationException>(() => harness.Orchestrator.ResumeAsync(paused.ExecutionId));

        harness.TenantContext.TenantId = OrchestratorHarness.TenantId;
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
    }
}
