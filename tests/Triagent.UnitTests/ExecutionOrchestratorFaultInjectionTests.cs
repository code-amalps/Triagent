using Microsoft.EntityFrameworkCore;
using Shouldly;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Xunit;

namespace Triagent.UnitTests;

/// <summary>
/// M5-S02 fault-injection harness: crashes at every step boundary through the test-only IFaultInjector,
/// then resumes and proves persisted state is reused, no LLM step is repeated, and no tool effect is duplicated.
/// </summary>
public sealed class ExecutionOrchestratorFaultInjectionTests
{
    private static readonly Guid ApproverId = OrchestratorHarness.ApproverId;

    public static IEnumerable<object[]> StepBoundaries()
    {
        foreach (var kind in ExecutionStepKinds.All)
        foreach (var boundary in Enum.GetValues<FaultBoundary>())
            yield return [kind, boundary];
    }

    [Theory]
    [MemberData(nameof(StepBoundaries))]
    public async Task Crash_at_every_step_boundary_resumes_without_repeating_llm_steps_or_duplicate_effects(
        string targetKind, FaultBoundary targetBoundary)
    {
        var injector = new ScriptedFaultInjector(targetKind, targetBoundary);
        await using var harness = new OrchestratorHarness(faultInjector: injector);
        harness.EnqueueRefundScenario();
        var correlationId = $"corr-crash-{targetKind.ToLowerInvariant()}-{targetBoundary.ToString().ToLowerInvariant()}";

        var crashes = 0;
        Guid? executionId = null;
        ExecutionRunResult? result = null;
        for (var attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                result = executionId is null
                    ? await harness.Orchestrator.StartAsync(harness.Ticket.Id, correlationId)
                    : await harness.Orchestrator.ResumeAsync(executionId.Value);
            }
            catch (SimulatedWorkerCrashException crash)
            {
                crashes++;
                crash.StepKind.ShouldBe(targetKind);
                crash.Boundary.ShouldBe(targetBoundary);
                executionId ??= (await harness.Db.Executions.SingleAsync(row => row.CorrelationId == correlationId)).Id;
                crash.ExecutionId.ShouldBe(executionId.Value);

                // Persisted state at the crash point matches the boundary: earlier steps Succeeded,
                // the target step Pending/Running/Succeeded, and every later step still Pending.
                var crashedSteps = await harness.StepsAsync(executionId.Value);
                var target = crashedSteps.Single(step => step.Kind == targetKind);
                target.Status.ShouldBe(targetBoundary switch
                {
                    FaultBoundary.BeforeStepStart => ExecutionStepStatuses.Pending,
                    FaultBoundary.AfterStepStart => ExecutionStepStatuses.Running,
                    _ => ExecutionStepStatuses.Succeeded
                });
                crashedSteps.Where(step => step.Seq < target.Seq).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
                crashedSteps.Where(step => step.Seq > target.Seq).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Pending);
                continue;
            }

            executionId ??= result!.ExecutionId;
            if (result!.Status is ExecutionStatuses.Succeeded or ExecutionStatuses.Failed or ExecutionStatuses.Abstained or ExecutionStatuses.Cancelled)
                break;

            if (result.Status == ExecutionStatuses.AwaitingApproval)
            {
                var pending = (await harness.ApprovalsAsync(executionId.Value)).Where(approval => approval.Status == "Pending").ToList();
                pending.ShouldNotBeEmpty();
                foreach (var approval in pending) await harness.DecideAsync(approval.Id, "Approved", ApproverId);
                continue;
            }

            throw new InvalidOperationException($"Unexpected execution status '{result.Status}'.");
        }

        injector.FiredCount.ShouldBe(1);
        injector.Checkpoints.ShouldContain(checkpoint =>
            string.Equals(checkpoint.StepKind, targetKind, StringComparison.Ordinal) && checkpoint.Boundary == targetBoundary);
        crashes.ShouldBe(1);
        result.ShouldNotBeNull();
        result!.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        result.AwaitingApproval.ShouldBeFalse();
        result.Error.ShouldBeNull();

        var execution = await harness.ExecutionAsync(executionId!.Value);
        execution.Status.ShouldBe(ExecutionStatuses.Succeeded);
        execution.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        execution.CompletedAt.ShouldNotBeNull();
        execution.Error.ShouldBeNull();
        var ticket = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        ticket.Status.ShouldBe(TicketStatuses.Resolved);
        var steps = await harness.StepsAsync(executionId.Value);
        steps.Select(step => step.Kind).ShouldBe(ExecutionStepKinds.All);
        steps.ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);

        // No LLM step is repeated after any crash boundary: exactly one classify, plan and compose call.
        harness.LlmClient.Requests.Select(request => request.Purpose).ShouldBe(
            new[] { LlmPurposes.Classify, LlmPurposes.Plan, LlmPurposes.Compose });
        (await harness.Db.LlmCalls.CountAsync()).ShouldBe(3);
        harness.Kb.Calls.Count.ShouldBe(1);

        // No tool effect is duplicated: each lookup and each approved write ran exactly once, with distinct keys.
        harness.Tools.Calls.Select(call => call.Tool).ShouldBe(
            new[] { "crm.find_customer", "billing.get_orders", "billing.issue_refund", "helpdesk.add_reply" });
        var writeKeys = harness.Tools.Calls
            .Where(call => call.Tool is "billing.issue_refund" or "helpdesk.add_reply")
            .Select(call => call.Context.IdempotencyKey)
            .ToList();
        writeKeys.ShouldAllBe(key => !string.IsNullOrWhiteSpace(key));
        writeKeys.Distinct(StringComparer.Ordinal).Count().ShouldBe(2);

        var approvals = await harness.ApprovalsAsync(executionId.Value);
        approvals.Count.ShouldBe(2);
        approvals.ShouldAllBe(approval => approval.Status == "Approved");
        approvals.Select(approval => approval.ToolName).ShouldBe(new[] { "billing.issue_refund", "helpdesk.add_reply" });
    }
}

internal sealed class ScriptedFaultInjector(string targetStepKind, FaultBoundary targetBoundary, int crashes = 1) : IFaultInjector
{
    private readonly object gate = new();
    private int remaining = crashes;

    public List<(Guid ExecutionId, string StepKind, FaultBoundary Boundary)> Checkpoints { get; } = [];
    public int FiredCount { get; private set; }

    public void OnStepBoundary(Guid executionId, string stepKind, FaultBoundary boundary)
    {
        lock (gate)
        {
            Checkpoints.Add((executionId, stepKind, boundary));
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
