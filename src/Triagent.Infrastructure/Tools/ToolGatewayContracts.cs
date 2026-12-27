using System.Text.Json;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Orchestration;

namespace Triagent.Infrastructure.Tools;

/// <summary>Values persisted in idempotency_records.status (docs/04-DATA-MODEL.md).</summary>
public static class ToolIdempotencyStatuses
{
    public const string InProgress = "InProgress";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
}

/// <summary>
/// Proof that a human approved one exact tool invocation (docs/06 section 6). The gateway re-checks
/// status, tool, arguments hash, expiry and execution binding at execution time.
/// </summary>
public sealed record ToolApprovalProof(
    string Tool,
    string ArgsHash,
    DateTimeOffset ExpiresAt,
    string Status = "Approved",
    Guid? ApprovalId = null,
    Guid? DecidedByUserId = null,
    DateTimeOffset? DecidedAt = null,
    Guid? ExecutionId = null)
{
    public bool IsValidFor(string tool, string argsHash, DateTimeOffset now, Guid? executionId) =>
        string.Equals(Status, "Approved", StringComparison.Ordinal)
        && string.Equals(Tool, tool, StringComparison.Ordinal)
        && string.Equals(ArgsHash, argsHash, StringComparison.Ordinal)
        && ExpiresAt > now
        && ExecutionId == executionId;
}

/// <summary>
/// One tool invocation as seen by the gateway: execution context, approval proof and the effective
/// policy context for the calling phase. Policy is fail-closed (empty AllowedTools by default).
/// </summary>
public sealed record ToolInvocationContext
{
    public Guid? ExecutionId { get; init; }
    public string CorrelationId { get; init; } = "";
    public int? StepSeq { get; init; }
    public string Phase { get; init; } = "";
    public string? IdempotencyKey { get; init; }
    public ToolApprovalProof? Approval { get; init; }
    public PolicyContext Policy { get; init; } = new();
    public string? CustomerId { get; init; }
}

/// <summary>
/// Sole entry point for every tool call: registry/allowlist, schema, semantic ownership binding, policy,
/// approval proof, idempotency hook, execute, audit (docs/03 and docs/06 section 4).
/// </summary>
public interface IToolGateway
{
    Task<ToolExecutionResult> ExecuteAsync(string toolName, JsonElement args, ToolInvocationContext context,
        CancellationToken cancellationToken = default);
}
