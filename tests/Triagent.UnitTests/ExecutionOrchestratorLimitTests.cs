using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ExecutionOrchestratorLimitTests
{
    private static readonly Guid ApproverId = OrchestratorHarness.ApproverId;

    [Fact]
    public async Task Llm_call_limit_stops_pipeline_before_compose_call()
    {
        await using var harness = new OrchestratorHarness(
            options: new OrchestrationOptions { MaxLlmCallsPerExecution = 2 });
        harness.EnqueueOrderStatusScenario();

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-limit-calls");

        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.Error.ShouldBe(ExecutionErrorCodes.LlmLimitCalls);
        result.AwaitingApproval.ShouldBeFalse();

        var steps = await harness.StepsAsync(result.ExecutionId);
        steps.Take(7).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps[7].Kind.ShouldBe(ExecutionStepKinds.Compose);
        steps[7].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[7].Error.ShouldBe(ExecutionErrorCodes.LlmLimitCalls);
        steps[8].Status.ShouldBe(ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[9].Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe(ExecutionErrorCodes.LlmLimitCalls);

        harness.ScriptedLlm.Requests.Select(request => request.Purpose).ShouldBe(new[] { LlmPurposes.Classify, LlmPurposes.Plan });
        harness.ScriptedLlm.Remaining.ShouldBe(1);
        (await harness.Db.LlmCalls.CountAsync(call => call.ExecutionId == result.ExecutionId)).ShouldBe(2);
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[]
        {
            "crm.find_customer", "billing.get_orders", "helpdesk.add_internal_note", "helpdesk.add_internal_note",
            "helpdesk.update_ticket"
        });
        var note = harness.Tools.Calls.Last(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain(ExecutionErrorCodes.LlmLimitCalls);
        note.ShouldContain("Executed actions: helpdesk.add_internal_note=Succeeded.");
        note.ShouldContain("Pending actions: 0.");

        var execution = await harness.ExecutionAsync(result.ExecutionId);
        execution.Error.ShouldBe(ExecutionErrorCodes.LlmLimitCalls);
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.failed" && row.Reason == ExecutionErrorCodes.LlmLimitCalls);
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Token_budget_is_checked_after_an_llm_call_that_exceeds_it()
    {
        await using var harness = new OrchestratorHarness(
            options: new OrchestrationOptions { MaxTokensPerExecution = 100 });
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("order_status", 0.9, "Order question."),
            100, 40, "scripted-mock");

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-tokens-after");

        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.Error.ShouldBe(ExecutionErrorCodes.LlmLimitTokens);
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps[0].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[0].Error.ShouldBe(ExecutionErrorCodes.LlmLimitTokens);
        steps.Skip(1).Take(8).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[9].Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe(ExecutionErrorCodes.LlmLimitTokens);

        harness.ScriptedLlm.Requests.Count.ShouldBe(1);
        var execution = await harness.ExecutionAsync(result.ExecutionId);
        execution.PromptTokens.ShouldBe(100);
        execution.CompletionTokens.ShouldBe(40);
        execution.Error.ShouldBe(ExecutionErrorCodes.LlmLimitTokens);
        (await harness.Db.LlmCalls.CountAsync(call => call.ExecutionId == result.ExecutionId)).ShouldBe(1);
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain(ExecutionErrorCodes.LlmLimitTokens);
        note.ShouldContain("140/100");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Token_budget_is_checked_before_the_next_llm_call_is_made()
    {
        await using var harness = new OrchestratorHarness(
            options: new OrchestrationOptions { MaxTokensPerExecution = 120 });
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("order_status", 0.9, "Order question."),
            80, 40, "scripted-mock");
        harness.EnqueueOrderStatusScenario();

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-tokens-before");

        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.Error.ShouldBe(ExecutionErrorCodes.LlmLimitTokens);
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps.Take(3).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps[3].Kind.ShouldBe(ExecutionStepKinds.Plan);
        steps[3].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[3].Error.ShouldBe(ExecutionErrorCodes.LlmLimitTokens);
        steps.Skip(4).Take(5).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);

        harness.ScriptedLlm.Requests.Select(request => request.Purpose).ShouldBe(new[] { LlmPurposes.Classify });
        var execution = await harness.ExecutionAsync(result.ExecutionId);
        execution.PromptTokens.ShouldBe(80);
        execution.CompletionTokens.ShouldBe(40);
        (await harness.Db.LlmCalls.CountAsync(call => call.ExecutionId == result.ExecutionId)).ShouldBe(1);
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain(ExecutionErrorCodes.LlmLimitTokens);
        note.ShouldContain("120/120");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Execution_time_limit_counts_active_step_time_and_fails_escalates()
    {
        await using var harness = new OrchestratorHarness(
            options: new OrchestrationOptions { MaxExecutionSeconds = 1 });
        harness.EnqueueOrderStatusScenario();
        harness.Tools.Interceptor = (tool, _, _) =>
        {
            if (tool == "crm.find_customer") harness.Time.Advance(TimeSpan.FromSeconds(2));
            return null;
        };

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-limit-time");

        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.Error.ShouldBe(ExecutionErrorCodes.LimitTime);
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps.Take(2).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps[2].Kind.ShouldBe(ExecutionStepKinds.Lookup);
        steps[2].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[2].Error.ShouldBe(ExecutionErrorCodes.LimitTime);
        steps[2].LatencyMs.ShouldBe(2000);
        steps.Skip(3).Take(6).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[9].Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe(ExecutionErrorCodes.LimitTime);

        harness.ScriptedLlm.Requests.Count.ShouldBe(1);
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[]
        {
            "crm.find_customer", "billing.get_orders", "helpdesk.add_internal_note", "helpdesk.update_ticket"
        });
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain(ExecutionErrorCodes.LimitTime);
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.failed" && row.Reason == ExecutionErrorCodes.LimitTime);
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Human_approval_wait_time_does_not_count_against_execution_time_limit()
    {
        await using var harness = new OrchestratorHarness(
            options: new OrchestrationOptions { MaxExecutionSeconds = 10 });
        var paused = await harness.StartRefundPausedAsync("corr-time-paused");
        var refundApproval = (await harness.ApprovalsAsync(paused.ExecutionId)).Single();

        harness.Time.Advance(TimeSpan.FromMinutes(30));
        await harness.DecideAsync(refundApproval.Id, "Approved", ApproverId);
        var replyPaused = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);
        replyPaused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        var replyApproval = (await harness.ApprovalsAsync(paused.ExecutionId)).Single(row => row.ToolName == "helpdesk.add_reply");

        harness.Time.Advance(TimeSpan.FromMinutes(30));
        await harness.DecideAsync(replyApproval.Id, "Approved", ApproverId);
        var done = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        done.Status.ShouldBe(ExecutionStatuses.Succeeded);
        done.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        done.Error.ShouldBeNull();
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps.ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps.ShouldAllBe(step => step.LatencyMs != null && step.LatencyMs <= 10000);
        harness.Tools.Calls.Count(call => call.Tool == "billing.issue_refund").ShouldBe(1);
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_reply").ShouldBe(1);
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Resolved);
    }

    [Fact]
    public async Task Plan_exceeding_action_limit_fails_with_limit_actions_and_executes_no_plan()
    {
        await using var harness = new OrchestratorHarness(
            options: new OrchestrationOptions { MaxActionsPerExecution = 2 });
        var ticketRef = harness.TicketReference;
        var actions = string.Join(",", new[]
        {
            OrchestratorHarness.ActionJson("helpdesk.add_internal_note", harness.NoteArgs("Planned note one."), "First."),
            OrchestratorHarness.ActionJson("helpdesk.add_internal_note", harness.NoteArgs("Planned note two."), "Second."),
            OrchestratorHarness.ActionJson("helpdesk.update_ticket",
                JsonSerializer.Serialize(new Dictionary<string, object?> { ["ticket_id"] = ticketRef, ["add_tags"] = new[] { "planned" } }), "Third.")
        });
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("order_status", 0.9, "Order question."), 100, 40, "scripted-mock");
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.PlanJson(actions), 200, 60, "scripted-mock");

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-limit-actions");

        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.Error.ShouldBe(ExecutionErrorCodes.LimitActions);
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps.Take(3).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps[3].Kind.ShouldBe(ExecutionStepKinds.Plan);
        steps[3].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[3].Error.ShouldBe(ExecutionErrorCodes.LimitActions);
        steps.Skip(4).Take(5).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[9].Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe(ExecutionErrorCodes.LimitActions);

        harness.ScriptedLlm.Requests.Select(request => request.Purpose).ShouldBe(new[] { LlmPurposes.Classify, LlmPurposes.Plan });
        harness.ScriptedLlm.Remaining.ShouldBe(0);
        AssertNoPlannedActionsExecuted(harness);
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.failed" && row.Reason == ExecutionErrorCodes.LimitActions);
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    private static void AssertNoPlannedActionsExecuted(OrchestratorHarness harness)
    {
        var plannedTagCalls = harness.Tools.Calls.Where(call => call.Tool == "helpdesk.update_ticket"
            && call.Args.TryGetProperty("add_tags", out var tags)
            && tags.EnumerateArray().Any(tag => tag.GetString() == "planned")).ToList();
        plannedTagCalls.ShouldBeEmpty();
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_internal_note").ShouldBe(1);
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain(ExecutionErrorCodes.LimitActions);
        note.ShouldContain("Executed actions: none.");
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[]
        {
            "crm.find_customer", "billing.get_orders", "helpdesk.add_internal_note", "helpdesk.update_ticket"
        });
    }

    [Fact]
    public async Task Execution_pauses_until_all_required_approvals_are_decided_and_rejection_executes_no_write()
    {
        await using var harness = new OrchestratorHarness();
        harness.Tools.OrdersJson =
            """[{"id":"ord-1","customerId":"cust-1","productId":"sku-1","status":"Delivered","deliveryDate":"2026-12-01","total":149.99,"refunded":0},{"id":"ord-2","customerId":"cust-1","productId":"sku-2","status":"Delivered","deliveryDate":"2026-12-10","total":50,"refunded":0}]""";
        var actions = string.Join(",", new[]
        {
            OrchestratorHarness.RefundActionJson("""{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}""", "Refund first order."),
            OrchestratorHarness.RefundActionJson("""{"order_id":"ord-2","amount":19.99,"currency":"USD","reason_code":"late_delivery"}""", "Refund second order.")
        });
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("billing_refund", 0.92, "Two refunds requested."), 100, 40, "scripted-mock");
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.PlanJson(actions), 200, 60, "scripted-mock");

        var paused = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-multi-approval");

        paused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        paused.Outcome.ShouldBe(ExecutionOutcomes.None);
        var approvals = await harness.ApprovalsAsync(paused.ExecutionId);
        approvals.Count.ShouldBe(2);
        approvals.ShouldAllBe(row => row.Status == "Pending");
        approvals.ShouldAllBe(row => row.PolicyRuleIds.Contains(PolicyRuleIds.WriteHighApproval));
        approvals.Select(row => row.ToolName).Distinct().ShouldBe(new[] { "billing.issue_refund" });
        var firstApproval = approvals.Single(row => row.ProposedArgs.RootElement.GetProperty("order_id").GetString() == "ord-1");
        var secondApproval = approvals.Single(row => row.ProposedArgs.RootElement.GetProperty("order_id").GetString() == "ord-2");
        firstApproval.ArgsHash.ShouldNotBe(secondApproval.ArgsHash);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);

        await harness.DecideAsync(firstApproval.Id, "Approved", ApproverId);
        var stillPaused = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        stillPaused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        stillPaused.Outcome.ShouldBe(ExecutionOutcomes.None);
        stillPaused.AwaitingApproval.ShouldBeTrue();
        approvals = await harness.ApprovalsAsync(paused.ExecutionId);
        approvals.Single(row => row.Id == firstApproval.Id).Status.ShouldBe("Approved");
        approvals.Single(row => row.Id == secondApproval.Id).Status.ShouldBe("Pending");
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps[5].Status.ShouldBe(ExecutionStepStatuses.Running);
        steps[5].EndedAt.ShouldBeNull();
        steps[6].Status.ShouldBe(ExecutionStepStatuses.Pending);
        steps[5].Output.RootElement.GetProperty("decision").GetString().ShouldBe("Pending");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);

        await harness.DecideAsync(secondApproval.Id, "Rejected", ApproverId, "Second order is not eligible.");
        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.AwaitingApproval.ShouldBeFalse();
        steps = await harness.StepsAsync(paused.ExecutionId);
        steps[5].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[5].Output.RootElement.GetProperty("decision").GetString().ShouldBe("Rejected");
        steps.Skip(6).Take(3).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[9].Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe("approval_rejected");
        steps.Skip(6).Take(3).ShouldAllBe(step => step.Output.RootElement.GetProperty("skippedReason").GetString() == "approval_rejected");

        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);
        harness.ScriptedLlm.Remaining.ShouldBe(0);
        var escalationNote = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        escalationNote.ShouldContain("approval_rejected");
        escalationNote.ShouldContain("Executed actions: none.");
        escalationNote.ShouldContain("Pending actions: 2.");
        harness.Tools.Calls.Single(call => call.Tool == "helpdesk.update_ticket").Args
            .GetProperty("add_tags").EnumerateArray().Select(item => item.GetString()).ShouldContain("needs-human");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Approved_action_blocked_by_policy_change_escalates_on_resume_without_executing()
    {
        await using var harness = new OrchestratorHarness();
        var paused = await harness.StartRefundPausedAsync("corr-policy-on-resume");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).Single();
        await harness.DecideAsync(approval.Id, "Approved", ApproverId);
        var policy = await harness.Db.ToolPolicies.SingleAsync(row => row.ToolName == "billing.issue_refund");
        policy.Enabled = false;
        await harness.Db.SaveChangesAsync();

        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.AwaitingApproval.ShouldBeFalse();
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps.Take(6).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps[5].Output.RootElement.GetProperty("decision").GetString().ShouldBe("PolicyBlocked");
        steps.Skip(6).Take(3).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[9].Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe("policy_blocked_on_resume");

        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("policy_blocked_on_resume");
        note.ShouldContain("Executed actions: none.");
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == paused.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "policy.decision"
            && row.Summary.RootElement.GetProperty("phase").GetString() == "approval_resume"
            && row.Summary.RootElement.GetProperty("decision").GetString() == PolicyDecisions.Block);
        events.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "policy_blocked_on_resume");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }

    [Fact]
    public async Task Knowledge_base_failure_marks_retrieve_failed_and_escalates()
    {
        await using var harness = new OrchestratorHarness();
        harness.EnqueueOrderStatusScenario();
        harness.Kb.Failure = new InvalidOperationException("Synthetic FTS outage.");

        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, "corr-kb-failure");

        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.Error.ShouldBe(ExecutionErrorCodes.KbSearchFailed);
        var steps = await harness.StepsAsync(result.ExecutionId);
        steps[0].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[1].Kind.ShouldBe(ExecutionStepKinds.Retrieve);
        steps[1].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[1].Error.ShouldBe(ExecutionErrorCodes.KbSearchFailed);
        steps.Skip(2).Take(7).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[9].Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe(ExecutionErrorCodes.KbSearchFailed);
        harness.Kb.Calls.Count.ShouldBe(1);
        harness.ScriptedLlm.Requests.Count.ShouldBe(1);
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[] { "helpdesk.add_internal_note", "helpdesk.update_ticket" });
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain(ExecutionErrorCodes.KbSearchFailed);
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldContain(row => row.Action == "execution.failed" && row.Reason == ExecutionErrorCodes.KbSearchFailed);
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
    }
}
