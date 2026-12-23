using Microsoft.EntityFrameworkCore;
using Shouldly;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Llm;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ExecutionOrchestratorResumeTests
{
    private static readonly Guid ApproverId = OrchestratorHarness.ApproverId;

    [Theory]
    [InlineData(ExecutionStepKinds.Classify)]
    [InlineData(ExecutionStepKinds.Retrieve)]
    [InlineData(ExecutionStepKinds.Lookup)]
    [InlineData(ExecutionStepKinds.Plan)]
    [InlineData(ExecutionStepKinds.PolicyCheck)]
    [InlineData(ExecutionStepKinds.ApprovalWait)]
    [InlineData(ExecutionStepKinds.ToolCall)]
    [InlineData(ExecutionStepKinds.Compose)]
    [InlineData(ExecutionStepKinds.Reply)]
    [InlineData(ExecutionStepKinds.Finalize)]
    public async Task Resume_from_each_step_reuses_completed_steps_and_reaches_resolved(string targetKind)
    {
        await using var harness = new OrchestratorHarness(llmClient: new HeuristicMockLlmClient());
        var correlationId = "corr-resume-" + targetKind.ToLowerInvariant();

        var firstPause = await harness.Orchestrator.StartAsync(harness.Ticket.Id, correlationId);
        firstPause.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        var executionId = firstPause.ExecutionId;
        var firstApproval = (await harness.ApprovalsAsync(executionId)).ShouldHaveSingleItem();
        firstApproval.ToolName.ShouldBe("helpdesk.add_reply");
        await harness.DecideAsync(firstApproval.Id, "Approved", ApproverId);
        var completed = await harness.Orchestrator.ResumeAsync(executionId);
        completed.Status.ShouldBe(ExecutionStatuses.Succeeded);
        completed.Outcome.ShouldBe(ExecutionOutcomes.Resolved);

        var targetIndex = ExecutionStepKinds.All.ToList().IndexOf(targetKind);
        targetIndex.ShouldBeGreaterThanOrEqualTo(0);
        var stepsBefore = await harness.StepsAsync(executionId);
        stepsBefore.ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        var earlierSnapshot = stepsBefore.Take(targetIndex).Select(step => new
        {
            step.Id,
            step.Status,
            step.EndedAt,
            step.LatencyMs,
            step.IdempotencyKey,
            Input = step.Input.RootElement.GetRawText(),
            Output = step.Output.RootElement.GetRawText()
        }).ToList();

        var baselineLlmCount = harness.LlmClient.Requests.Count;
        harness.LlmClient.Requests.Select(request => request.Purpose).ShouldBe(
            new[] { LlmPurposes.Classify, LlmPurposes.Plan, LlmPurposes.Compose });
        var baselineKbCount = harness.Kb.Calls.Count;
        baselineKbCount.ShouldBe(1);
        var baselineToolCount = harness.Tools.Calls.Count;
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(new[]
        {
            "crm.find_customer", "billing.get_orders", "helpdesk.add_internal_note", "helpdesk.add_reply"
        });

        await harness.RewindToStepAsync(executionId, targetKind);
        var rewound = await harness.StepsAsync(executionId);
        rewound[targetIndex].Status.ShouldBe(ExecutionStepStatuses.Running);
        rewound.Skip(targetIndex + 1).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Pending);

        var resumed = await harness.Orchestrator.ResumeAsync(executionId);
        if (resumed.Status == ExecutionStatuses.AwaitingApproval)
        {
            var pending = await harness.ApprovalsAsync(executionId);
            pending.ShouldHaveSingleItem();
            pending[0].Status.ShouldBe("Pending");
            pending[0].ToolName.ShouldBe("helpdesk.add_reply");
            pending[0].ArgsHash.ShouldBe(ApprovalArgsHash.Compute(pending[0].ToolName, pending[0].ProposedArgs.RootElement));
            await harness.DecideAsync(pending[0].Id, "Approved", ApproverId);
            resumed = await harness.Orchestrator.ResumeAsync(executionId);
        }

        resumed.Status.ShouldBe(ExecutionStatuses.Succeeded);
        resumed.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        resumed.AwaitingApproval.ShouldBeFalse();
        resumed.Error.ShouldBeNull();

        var stepsAfter = await harness.StepsAsync(executionId);
        stepsAfter.Select(step => step.Kind).ShouldBe(ExecutionStepKinds.All);
        stepsAfter.ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        foreach (var earlier in earlierSnapshot)
        {
            var current = stepsAfter.Single(step => step.Id == earlier.Id);
            current.Status.ShouldBe(earlier.Status);
            current.EndedAt.ShouldBe(earlier.EndedAt);
            current.LatencyMs.ShouldBe(earlier.LatencyMs);
            current.IdempotencyKey.ShouldBe(earlier.IdempotencyKey);
            current.Input.RootElement.GetRawText().ShouldBe(earlier.Input);
            current.Output.RootElement.GetRawText().ShouldBe(earlier.Output);
        }

        var newPurposes = harness.LlmClient.Requests.Skip(baselineLlmCount).Select(request => request.Purpose).ToList();
        var expectedPurposes = new List<string>();
        if (targetIndex <= 0) expectedPurposes.Add(LlmPurposes.Classify);
        if (targetIndex <= 3) expectedPurposes.Add(LlmPurposes.Plan);
        if (targetIndex <= 7) expectedPurposes.Add(LlmPurposes.Compose);
        newPurposes.ShouldBe(expectedPurposes);

        harness.Kb.Calls.Count.ShouldBe(baselineKbCount + (targetIndex <= 1 ? 1 : 0));

        var newTools = harness.Tools.Calls.Skip(baselineToolCount).Select(call => call.Tool).ToList();
        var expectedTools = new List<string>();
        if (targetIndex <= 2) expectedTools.AddRange(["crm.find_customer", "billing.get_orders"]);
        if (targetIndex <= 6) expectedTools.Add("helpdesk.add_internal_note");
        if (targetIndex <= 8) expectedTools.Add("helpdesk.add_reply");
        newTools.ShouldBe(expectedTools);

        var approvals = await harness.ApprovalsAsync(executionId);
        var finalApproval = approvals.ShouldHaveSingleItem();
        finalApproval.Status.ShouldBe("Approved");
        finalApproval.ExecutionId.ShouldBe(executionId);

        var execution = await harness.ExecutionAsync(executionId);
        execution.Status.ShouldBe(ExecutionStatuses.Succeeded);
        execution.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        execution.CompletedAt.ShouldNotBeNull();
        execution.Error.ShouldBeNull();
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Resolved);
    }

    [Fact]
    public async Task Cancellation_during_compose_leaves_steps_persisted_and_resume_continues_without_repeating_completed_work()
    {
        await using var harness = new OrchestratorHarness();
        var started = await harness.StartRefundPausedAsync("corr-cancel");
        var executionId = started.ExecutionId;
        var refundApproval = (await harness.ApprovalsAsync(executionId)).ShouldHaveSingleItem();
        await harness.DecideAsync(refundApproval.Id, "Approved", ApproverId);

        // Simulate caller cancellation (worker shutdown) while the Compose LLM call is in flight.
        harness.LlmClient.BeforeCall = (request, _) =>
            request.Purpose == LlmPurposes.Compose
                ? throw new OperationCanceledException("Simulated worker shutdown.")
                : Task.CompletedTask;
        await Should.ThrowAsync<OperationCanceledException>(() => harness.Orchestrator.ResumeAsync(executionId));

        var interrupted = await harness.ExecutionAsync(executionId);
        interrupted.Status.ShouldBe(ExecutionStatuses.Running);
        interrupted.Outcome.ShouldBe(ExecutionOutcomes.None);
        interrupted.CompletedAt.ShouldBeNull();
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Triaging);
        var steps = await harness.StepsAsync(executionId);
        steps.Take(7).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps[7].Kind.ShouldBe(ExecutionStepKinds.Compose);
        steps[7].Status.ShouldBe(ExecutionStepStatuses.Running);
        steps[8].Status.ShouldBe(ExecutionStepStatuses.Pending);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Pending);
        (await harness.ApprovalsAsync(executionId)).ShouldHaveSingleItem().Status.ShouldBe("Approved");
        harness.Tools.Calls.Count(call => call.Tool == "billing.issue_refund").ShouldBe(1);
        harness.ScriptedLlm.Requests.Select(request => request.Purpose).ShouldBe(new[] { LlmPurposes.Classify, LlmPurposes.Plan });
        harness.LlmClient.Requests.Select(request => request.Purpose).ShouldBe(
            new[] { LlmPurposes.Classify, LlmPurposes.Plan, LlmPurposes.Compose });

        harness.LlmClient.BeforeCall = null;
        harness.EnqueueComposeOnly("Your refund has been processed.");
        var resumed = await harness.Orchestrator.ResumeAsync(executionId);

        resumed.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        resumed.Outcome.ShouldBe(ExecutionOutcomes.None);
        steps = await harness.StepsAsync(executionId);
        steps.Take(8).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        steps[8].Kind.ShouldBe(ExecutionStepKinds.Reply);
        steps[8].Status.ShouldBe(ExecutionStepStatuses.Running);
        steps[9].Status.ShouldBe(ExecutionStepStatuses.Pending);
        harness.Tools.Calls.Count(call => call.Tool == "billing.issue_refund").ShouldBe(1);
        harness.ScriptedLlm.Requests.Select(request => request.Purpose).ShouldBe(
            new[] { LlmPurposes.Classify, LlmPurposes.Plan, LlmPurposes.Compose });
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");

        var replyApproval = (await harness.ApprovalsAsync(executionId)).Single(row => row.ToolName == "helpdesk.add_reply");
        replyApproval.Status.ShouldBe("Pending");
        await harness.DecideAsync(replyApproval.Id, "Approved", ApproverId);
        var done = await harness.Orchestrator.ResumeAsync(executionId);
        done.Status.ShouldBe(ExecutionStatuses.Succeeded);
        done.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        harness.Tools.Calls.Count(call => call.Tool == "billing.issue_refund").ShouldBe(1);
        harness.Tools.Calls.Count(call => call.Tool == "helpdesk.add_reply").ShouldBe(1);
        var events = await harness.Db.AuditEvents.Where(row => row.ExecutionId == executionId).ToListAsync();
        events.Count(row => row.Action == "step.resumed").ShouldBeGreaterThanOrEqualTo(1);
    }
}