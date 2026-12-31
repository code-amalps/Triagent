namespace Triagent.Application.Orchestration;

/// <summary>
/// Step boundaries at which a test/dev fault injector can simulate a worker crash.
/// </summary>
public enum FaultBoundary
{
    /// <summary>Before the step is marked Running; earlier steps are persisted and this step is still Pending.</summary>
    BeforeStepStart,

    /// <summary>After the step is persisted as Running and before its work executes; no output exists yet.</summary>
    AfterStepStart,

    /// <summary>After the step outcome is persisted; this step is Succeeded/Failed and later steps are still Pending.</summary>
    AfterStepCompleted
}

/// <summary>
/// Test/dev-only crash injection hook (M5-S02). The orchestrator calls it at every step boundary; an
/// implementation may throw to simulate a worker crash between persisted steps. Production composition
/// registers no implementation (the orchestrator parameter defaults to null), so production runs never inject faults.
/// </summary>
public interface IFaultInjector
{
    void OnStepBoundary(Guid executionId, string stepKind, FaultBoundary boundary);
}

/// <summary>
/// Thrown by a test/dev <see cref="IFaultInjector"/> to simulate a worker process crash at a persisted step boundary.
/// Persisted state stays as it was at the boundary and the execution can be resumed from the first non-Succeeded step.
/// </summary>
public sealed class SimulatedWorkerCrashException(Guid executionId, string stepKind, FaultBoundary boundary)
    : Exception($"Simulated worker crash at {boundary} boundary of step '{stepKind}' for execution {executionId}.")
{
    public Guid ExecutionId { get; } = executionId;
    public string StepKind { get; } = stepKind;
    public FaultBoundary Boundary { get; } = boundary;
}
