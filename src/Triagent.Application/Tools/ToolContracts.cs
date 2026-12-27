using System.Text.Json;

namespace Triagent.Application.Tools;

public static class ToolRiskLevels
{
    public const string Read = "Read";
    public const string WriteLow = "WriteLow";
    public const string WriteMedium = "WriteMedium";
    public const string WriteHigh = "WriteHigh";
    public const string Unknown = "Unknown";
}

public static class ToolExecutionStatuses
{
    public const string Succeeded = "Succeeded";
    public const string NotFound = "NotFound";
    public const string InvalidArguments = "InvalidArguments";
    public const string UnknownTool = "UnknownTool";
    public const string Blocked = "Blocked";
    public const string ApprovalRequired = "ApprovalRequired";
    public const string NotConfigured = "NotConfigured";
    public const string Error = "Error";
}

public static class ToolErrorCodes
{
    public const string UnknownTool = "unknown_tool";
    public const string InvalidArguments = "invalid_arguments";
    public const string PolicyBlocked = "policy_blocked";
    public const string ApprovalRequired = "approval_required";
    public const string IdempotencyInProgress = "idempotency_in_progress";
    public const string IdempotencyContextRequired = "idempotency_context_required";
    public const string IdempotencyReplayFailed = "idempotency_replay_failed";
    public const string NotConfigured = "connector_not_configured";
    public const string NotFound = "not_found";
    public const string ConnectorError = "connector_error";
    public const string ConnectorUnavailable = "connector_unavailable";
    public const string TenantRequired = "tenant_required";
}

public sealed record ToolDefinition(
    string Name,
    string Connector,
    string Risk,
    bool PlanEligible,
    string Description,
    string ArgsSchemaJson)
{
    public bool RequiresApprovalByDefault => Risk is ToolRiskLevels.WriteMedium or ToolRiskLevels.WriteHigh;
}

public static class KnowledgeBaseSearchLimits
{
    public const int DefaultTopK = 5;
    public const int MaxTopK = 20;
    public const int MaxQueryLength = 300;
}

public sealed record KnowledgeBaseHit(Guid Id, string Title, string Body, string[] Tags, DateTimeOffset UpdatedAt);

public interface IKnowledgeBaseSearch
{
    Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default);
}

public sealed record ToolExecutionResult(
    string Tool,
    string Risk,
    string Status,
    JsonElement? Output = null,
    string? ErrorCode = null,
    string? Error = null,
    IReadOnlyList<string>? RuleIds = null,
    bool IdempotentReplay = false)
{
    private static readonly JsonSerializerOptions OutputJsonOptions = new(JsonSerializerDefaults.Web);

    public bool Succeeded => Status == ToolExecutionStatuses.Succeeded;

    public static ToolExecutionResult Ok(ToolDefinition definition, object? output) =>
        new(definition.Name, definition.Risk, ToolExecutionStatuses.Succeeded,
            output is null ? null : JsonSerializer.SerializeToElement(output, OutputJsonOptions));

    public static ToolExecutionResult NotFound(ToolDefinition definition) =>
        new(definition.Name, definition.Risk, ToolExecutionStatuses.NotFound,
            ErrorCode: ToolErrorCodes.NotFound, Error: "The requested resource was not found.");

    public static ToolExecutionResult InvalidArguments(ToolDefinition definition, IReadOnlyList<string> errors) =>
        new(definition.Name, definition.Risk, ToolExecutionStatuses.InvalidArguments,
            ErrorCode: ToolErrorCodes.InvalidArguments, Error: string.Join("; ", errors));

    public static ToolExecutionResult Blocked(ToolDefinition definition, IReadOnlyList<string> ruleIds, string reason) =>
        new(definition.Name, definition.Risk, ToolExecutionStatuses.Blocked,
            ErrorCode: ToolErrorCodes.PolicyBlocked, Error: reason,
            RuleIds: ruleIds.ToArray());

    public static ToolExecutionResult ApprovalRequired(ToolDefinition definition, IReadOnlyList<string> ruleIds, string reason) =>
        new(definition.Name, definition.Risk, ToolExecutionStatuses.ApprovalRequired,
            ErrorCode: ToolErrorCodes.ApprovalRequired, Error: reason,
            RuleIds: ruleIds.ToArray());

    public static ToolExecutionResult NotConfigured(ToolDefinition definition, string connector) =>
        new(definition.Name, definition.Risk, ToolExecutionStatuses.NotConfigured,
            ErrorCode: ToolErrorCodes.NotConfigured,
            Error: $"No enabled '{connector}' connector is configured for this tenant.");

    public static ToolExecutionResult UnknownTool(string toolName, IReadOnlyList<string>? ruleIds = null) =>
        new(toolName, ToolRiskLevels.Unknown, ToolExecutionStatuses.UnknownTool,
            ErrorCode: ToolErrorCodes.UnknownTool, Error: "The tool is not registered.", RuleIds: ruleIds);

    public static ToolExecutionResult Failure(ToolDefinition definition, string errorCode, string error,
        IReadOnlyList<string>? ruleIds = null) =>
        new(definition.Name, definition.Risk, ToolExecutionStatuses.Error,
            ErrorCode: errorCode, Error: error, RuleIds: ruleIds);
}
