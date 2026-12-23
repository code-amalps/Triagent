using Microsoft.EntityFrameworkCore;
using Shouldly;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ExecutionOrchestratorAgentTests
{
    private static readonly Guid ApproverId = OrchestratorHarness.ApproverId;

    [Fact]
    public async Task Missing_or_disabled_default_agent_fails_with_no_default_agent_and_no_llm_calls()
    {
        await using (var harness = new OrchestratorHarness(seedDefaultAgent: false))
        {
            await AssertNoDefaultAgentAsync(harness, "corr-no-agent");
        }

        await using (var harness = new OrchestratorHarness(seedDefaultAgent: false))
        {
            harness.AddAgent(Guid.Parse("00000000-0000-4000-8000-000000000001"), isDefault: true, isEnabled: false, version: 5);
            harness.AddAgent(Guid.Parse("00000000-0000-4000-8000-000000000002"), isDefault: false, isEnabled: true, version: 6);
            await AssertNoDefaultAgentAsync(harness, "corr-disabled-default");
        }
    }

    private static async Task AssertNoDefaultAgentAsync(OrchestratorHarness harness, string correlationId)
    {
        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, correlationId);

        result.TicketId.ShouldBe(harness.Ticket.Id);
        result.Status.ShouldBe(ExecutionStatuses.Failed);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.AwaitingApproval.ShouldBeFalse();
        result.Error.ShouldBe(ExecutionErrorCodes.NoDefaultAgent);

        var steps = await harness.StepsAsync(result.ExecutionId);
        steps.Select(step => step.Kind).ShouldBe(ExecutionStepKinds.All);
        steps[0].Status.ShouldBe(ExecutionStepStatuses.Failed);
        steps[0].Error.ShouldBe(ExecutionErrorCodes.NoDefaultAgent);
        steps.Skip(1).Take(8).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Skipped);
        steps.Skip(1).Take(8).ShouldAllBe(step => step.Output.RootElement.GetProperty("skippedReason").GetString() == ExecutionErrorCodes.NoDefaultAgent);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps[9].Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe(ExecutionErrorCodes.NoDefaultAgent);

        var execution = await harness.ExecutionAsync(result.ExecutionId);
        execution.AgentId.ShouldBeNull();
        execution.AgentVersion.ShouldBe(0);
        execution.AgentConfigSnapshot.RootElement.ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Object);
        execution.AgentConfigSnapshot.RootElement.EnumerateObject().ShouldBeEmpty();
        execution.Status.ShouldBe(ExecutionStatuses.Failed);
        execution.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        execution.Error.ShouldBe(ExecutionErrorCodes.NoDefaultAgent);
        execution.CompletedAt.ShouldNotBeNull();

        harness.LlmClient.Requests.ShouldBeEmpty();
        harness.ScriptedLlm.Requests.ShouldBeEmpty();
        harness.Kb.Calls.ShouldBeEmpty();
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[] { "helpdesk.add_internal_note", "helpdesk.update_ticket" });
        var note = harness.Tools.Calls[0].Args.GetProperty("note").GetString()!;
        note.ShouldContain(ExecutionErrorCodes.NoDefaultAgent);
        note.ShouldContain("Executed actions: none.");
        note.ShouldContain("Pending actions: 0.");
        harness.Tools.Calls[1].Args.GetProperty("add_tags").EnumerateArray()
            .Select(item => item.GetString()).ShouldContain("needs-human");

        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Escalated);
        ticket.Category.ShouldBeNull();
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == result.ExecutionId).ToListAsync();
        events.ShouldNotBeEmpty();
        events.ShouldAllBe(row => row.CorrelationId == correlationId);
        events.ShouldContain(row => row.Action == "step.failed"
            && row.Summary.RootElement.GetProperty("errorCode").GetString() == ExecutionErrorCodes.NoDefaultAgent);
        events.ShouldContain(row => row.Action == "execution.failed" && row.Reason == ExecutionErrorCodes.NoDefaultAgent);
        events.ShouldContain(row => row.Action == "step.skipped");
        (await harness.Db.Approvals.ToListAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Default_agent_is_selected_by_id_and_snapshot_is_used_on_resume_after_agent_changes()
    {
        await using var harness = new OrchestratorHarness();
        var selectedId = Guid.Parse("00000000-0000-4000-8000-000000000001");
        const string selectedPrompt = "You are the selected secondary agent.";
        string[] selectedTools = ["helpdesk.add_internal_note", "helpdesk.update_ticket", "billing.issue_refund"];
        harness.AddAgent(selectedId, isDefault: true, isEnabled: true, version: 7, systemPrompt: selectedPrompt,
            allowedTools: selectedTools, temperature: 0.4m);

        var paused = await harness.StartRefundPausedAsync("corr-agent-snapshot");
        var executionId = paused.ExecutionId;

        paused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        var execution = await harness.ExecutionAsync(executionId);
        execution.AgentId.ShouldBe(selectedId);
        execution.AgentVersion.ShouldBe(7);
        var snapshot = execution.AgentConfigSnapshot.RootElement;
        snapshot.GetProperty("agentId").GetGuid().ShouldBe(selectedId);
        snapshot.GetProperty("version").GetInt32().ShouldBe(7);
        snapshot.GetProperty("systemPrompt").GetString().ShouldBe(selectedPrompt);
        snapshot.GetProperty("model").GetString().ShouldBe("scripted-mock");
        snapshot.GetProperty("temperature").GetDouble().ShouldBe(0.4d);
        snapshot.GetProperty("allowedTools").EnumerateArray().Select(item => item.GetString()).ShouldBe(selectedTools);

        harness.LlmClient.Requests.Count.ShouldBe(2);
        harness.LlmClient.Requests.ShouldAllBe(request => request.SystemPrompt.StartsWith(selectedPrompt, StringComparison.Ordinal));
        harness.LlmClient.Requests.ShouldAllBe(request => request.SystemPrompt.Contains("untrusted data", StringComparison.Ordinal));
        harness.LlmClient.Requests.ShouldAllBe(request => request.Temperature == 0.4d);

        // The agent is edited and disabled after the execution started; the persisted snapshot must still drive the resume.
        var tracked = await harness.Db.Agents.SingleAsync(row => row.Id == selectedId);
        tracked.IsEnabled = false;
        tracked.IsDefault = false;
        tracked.SystemPrompt = "CHANGED PROMPT AFTER SNAPSHOT";
        tracked.Version = 99;
        tracked.AllowedTools = ["helpdesk.update_ticket"];
        tracked.Temperature = 1.5m;
        await harness.Db.SaveChangesAsync();

        var refundApproval = (await harness.ApprovalsAsync(executionId)).Single();
        await harness.DecideAsync(refundApproval.Id, "Approved", ApproverId);
        var replyPaused = await harness.Orchestrator.ResumeAsync(executionId);
        replyPaused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        var replyApproval = (await harness.ApprovalsAsync(executionId)).Single(row => row.ToolName == "helpdesk.add_reply");
        await harness.DecideAsync(replyApproval.Id, "Approved", ApproverId);
        var done = await harness.Orchestrator.ResumeAsync(executionId);

        done.Status.ShouldBe(ExecutionStatuses.Succeeded);
        done.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        harness.Tools.Calls.Count(call => call.Tool == "billing.issue_refund").ShouldBe(1);
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_reply").ShouldBe(1);
        harness.LlmClient.Requests.Select(request => request.Purpose).ShouldBe(
            new[] { LlmPurposes.Classify, LlmPurposes.Plan, LlmPurposes.Compose });
        harness.LlmClient.Requests.ShouldAllBe(request => request.SystemPrompt.StartsWith(selectedPrompt, StringComparison.Ordinal));
        harness.LlmClient.Requests.ShouldAllBe(request => !request.SystemPrompt.Contains("CHANGED PROMPT", StringComparison.Ordinal));
        harness.LlmClient.Requests.ShouldAllBe(request => request.Temperature == 0.4d);

        execution = await harness.ExecutionAsync(executionId);
        execution.AgentId.ShouldBe(selectedId);
        execution.AgentVersion.ShouldBe(7);
        execution.AgentConfigSnapshot.RootElement.GetProperty("systemPrompt").GetString().ShouldBe(selectedPrompt);
        execution.AgentConfigSnapshot.RootElement.GetProperty("allowedTools").EnumerateArray()
            .Select(item => item.GetString()).ShouldContain("billing.issue_refund");
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Resolved);
    }
}
