using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Triagent.Application.Orchestration;

public static class ExecutionStepKinds
{
    public const string Classify = "Classify";
    public const string Retrieve = "Retrieve";
    public const string Lookup = "Lookup";
    public const string Plan = "Plan";
    public const string PolicyCheck = "PolicyCheck";
    public const string ApprovalWait = "ApprovalWait";
    public const string ToolCall = "ToolCall";
    public const string Compose = "Compose";
    public const string Reply = "Reply";
    public const string Finalize = "Finalize";

    public static readonly IReadOnlyList<string> All =
    [
        Classify, Retrieve, Lookup, Plan, PolicyCheck, ApprovalWait, ToolCall, Compose, Reply, Finalize
    ];
}

public static class ExecutionStepStatuses
{
    public const string Pending = "Pending";
    public const string Running = "Running";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Skipped = "Skipped";
}

public static class ExecutionStatuses
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string AwaitingApproval = "AwaitingApproval";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string Abstained = "Abstained";
    public const string Cancelled = "Cancelled";
}

public static class ExecutionOutcomes
{
    public const string None = "None";
    public const string Resolved = "Resolved";
    public const string Escalated = "Escalated";
    public const string Abstained = "Abstained";
}

public static class PolicyDecisions
{
    public const string Allow = "Allow";
    public const string RequireApproval = "RequireApproval";
    public const string Block = "Block";
}

/// <summary>
/// Rule identifiers emitted by the policy engine (docs/06-AGENT-DESIGN.md section 5).
/// POL-OVERRIDE is not a table rule: it identifies tenant tool-policy approval tightening for non-WriteHigh/WriteMedium tools.
/// </summary>
public static class PolicyRuleIds
{
    public const string UnknownTool = "POL-001";
    public const string ToolDisabled = "POL-002";
    public const string ToolNotAllowed = "POL-003";
    public const string InvalidArguments = "POL-004";
    public const string RefundOwnership = "POL-010";
    public const string RefundCap = "POL-011";
    public const string RefundOrderTotal = "POL-012";
    public const string RefundWindow = "POL-013";
    public const string RefundOrderStatus = "POL-014";
    public const string CreditCap = "POL-020";
    public const string SubscriptionOwnership = "POL-030";
    public const string RefundVelocity = "POL-040";
    public const string ToolRateLimit = "POL-041";
    public const string WriteHighApproval = "POL-050";
    public const string ReplyApproval = "POL-051";
    public const string AutoSend = "POL-052";
    public const string TenantApprovalOverride = "POL-OVERRIDE";

    /// <summary>Every rule ID in the docs/06 section 5 table, in rule order.</summary>
    public static readonly IReadOnlyList<string> Documented =
    [
        UnknownTool, ToolDisabled, ToolNotAllowed, InvalidArguments, RefundOwnership, RefundCap,
        RefundOrderTotal, RefundWindow, RefundOrderStatus, CreditCap, SubscriptionOwnership,
        RefundVelocity, ToolRateLimit, WriteHighApproval, ReplyApproval, AutoSend
    ];
}

public static class ExecutionErrorCodes
{
    public const string NoDefaultAgent = "no_default_agent";
    public const string LlmInvalidOutput = "llm_invalid_output";
    public const string ProviderUnavailable = "provider_unavailable";
    public const string LlmLimitCalls = "limit_llm_calls";
    public const string LlmLimitTokens = "limit_tokens";
    public const string LimitTime = "limit_time";
    public const string LimitActions = "limit_actions";
    public const string KbSearchFailed = "kb_search_failed";
    public const string StepError = "step_error";
    public const string PolicyBlockedAtExecution = "policy_blocked_at_execution";
    public const string ApprovalRequired = "approval_required";
}

public static class OrchestrationLimits
{
    public const int MaxActionsPerExecution = 3;
    public const int MaxLlmCallsPerExecution = 5;
    public const int MaxStructuredAttempts = 2;
}

/// <summary>
/// Execution limits bound from the "Limits" configuration section:
/// Limits__MaxLlmCallsPerExecution, Limits__MaxTokensPerExecution, Limits__MaxExecutionSeconds.
/// </summary>
public sealed class OrchestrationOptions
{
    public const string SectionName = "Limits";

    public int MaxLlmCallsPerExecution { get; set; } = 5;
    public int MaxTokensPerExecution { get; set; } = 12000;
    public int MaxExecutionSeconds { get; set; } = 120;
    public int MaxActionsPerExecution { get; set; } = OrchestrationLimits.MaxActionsPerExecution;
}

public sealed record ExecutionRunResult(
    Guid ExecutionId,
    Guid TicketId,
    string Status,
    string Outcome,
    bool AwaitingApproval,
    string? Error = null);

/// <summary>
/// Persists a new Queued execution with its 10 pipeline steps and an agent snapshot without running it.
/// Used by the API so a manual run or retry can return an execution id before the Worker claims the job.
/// </summary>
public interface IExecutionPreparer
{
    Task<ExecutionRunResult> PrepareAsync(Guid ticketId, string? correlationId = null, Guid? initiatedByUserId = null,
        Guid? agentId = null, CancellationToken cancellationToken = default);
}

public interface IExecutionOrchestrator
{
    Task<ExecutionRunResult> PrepareAsync(Guid ticketId, string? correlationId = null, Guid? initiatedByUserId = null,
        Guid? agentId = null, CancellationToken cancellationToken = default);

    Task<ExecutionRunResult> StartAsync(Guid ticketId, string? correlationId = null, Guid? initiatedByUserId = null,
        CancellationToken cancellationToken = default);

    Task<ExecutionRunResult> RunAsync(Guid executionId, CancellationToken cancellationToken = default);

    Task<ExecutionRunResult> ResumeAsync(Guid executionId, CancellationToken cancellationToken = default);

    /// <summary>Finds the most recent execution already created for a ticket and correlation id, if any.</summary>
    Task<ExecutionRunResult?> FindByTicketAsync(Guid ticketId, string correlationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replays an execution from its recorded step results and idempotency keys: a Failed execution is reset
    /// from its failed step (completed steps and completed write actions are preserved), while non-Failed
    /// statuses behave like <see cref="RunAsync"/>.
    /// </summary>
    Task<ExecutionRunResult> ReplayAsync(Guid executionId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Canonical hash binding an approval to the exact tool name and arguments
/// (docs/06 section 6 and docs/04 invariant 4): SHA-256 of canonical JSON {"tool":..., "args":...}.
/// </summary>
public static class ApprovalArgsHash
{
    public static string Compute(string toolName, JsonElement args)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        var canonical = "{\"tool\":" + JsonSerializer.Serialize(toolName) + ",\"args\":" + Canonicalize(args) + "}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string Canonicalize(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var properties = element.EnumerateObject()
                    .OrderBy(property => property.Name, StringComparer.Ordinal)
                    .Select(property => JsonSerializer.Serialize(property.Name) + ":" + Canonicalize(property.Value));
                return "{" + string.Join(",", properties) + "}";
            case JsonValueKind.Array:
                return "[" + string.Join(",", element.EnumerateArray().Select(Canonicalize)) + "]";
            case JsonValueKind.String:
                return JsonSerializer.Serialize(element.GetString());
            case JsonValueKind.Number:
                return element.GetRawText();
            case JsonValueKind.True:
                return "true";
            case JsonValueKind.False:
                return "false";
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "null";
            default:
                return JsonSerializer.Serialize(element.GetRawText());
        }
    }
}
