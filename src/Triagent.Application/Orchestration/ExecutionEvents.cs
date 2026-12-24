using System.Text.Json;

namespace Triagent.Application.Orchestration;

/// <summary>
/// SignalR realtime contract from docs/05-API-CONTRACT.md: hub /hubs/executions, per-tenant
/// groups, and the two server-to-client events.
/// </summary>
public static class ExecutionEventGroups
{
    public const string HubPath = "/hubs/executions";
    public const string TenantPrefix = "tenant:";

    public static string Tenant(Guid tenantId) => $"{TenantPrefix}{tenantId:D}";
}

public static class ExecutionEventNames
{
    public const string ExecutionUpdated = "ExecutionUpdated";
    public const string ApprovalRequested = "ApprovalRequested";
}

/// <summary>PostgreSQL NOTIFY channel used to bridge worker-originated events into the API SignalR hub.</summary>
public static class ExecutionEventChannel
{
    public const string Name = "triagent_execution_events";
}

public sealed record ExecutionUpdatedEvent(Guid ExecutionId, string Status, string Outcome);

public sealed record ApprovalRequestedEvent(Guid ApprovalId, Guid ExecutionId, string ToolName);

public interface IExecutionEventPublisher
{
    Task PublishExecutionUpdatedAsync(Guid tenantId, Guid executionId, string status, string outcome,
        CancellationToken cancellationToken = default);

    Task PublishApprovalRequestedAsync(Guid tenantId, Guid approvalId, Guid executionId, string toolName,
        CancellationToken cancellationToken = default);
}

public sealed class NoOpExecutionEventPublisher : IExecutionEventPublisher
{
    public static NoOpExecutionEventPublisher Instance { get; } = new();

    public Task PublishExecutionUpdatedAsync(Guid tenantId, Guid executionId, string status, string outcome,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task PublishApprovalRequestedAsync(Guid tenantId, Guid approvalId, Guid executionId, string toolName,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// Transport envelope written to PostgreSQL NOTIFY by the Worker and relayed to SignalR by the API.
/// It carries identifiers and status only; never prompt, ticket or customer content.
/// </summary>
public sealed record ExecutionEventMessage(
    Guid TenantId,
    string EventName,
    Guid ExecutionId,
    string? Status,
    string? Outcome,
    Guid? ApprovalId,
    string? ToolName)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static ExecutionEventMessage ExecutionUpdated(Guid tenantId, Guid executionId, string status, string outcome) =>
        new(tenantId, ExecutionEventNames.ExecutionUpdated, executionId, status, outcome, null, null);

    public static ExecutionEventMessage ApprovalRequested(Guid tenantId, Guid approvalId, Guid executionId, string toolName) =>
        new(tenantId, ExecutionEventNames.ApprovalRequested, executionId, null, null, approvalId, toolName);

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static bool TryParse(string json, out ExecutionEventMessage? message)
    {
        message = null;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            var parsed = JsonSerializer.Deserialize<ExecutionEventMessage>(json, JsonOptions);
            if (parsed is null || parsed.TenantId == Guid.Empty || parsed.ExecutionId == Guid.Empty) return false;
            if (parsed.EventName == ExecutionEventNames.ExecutionUpdated)
            {
                if (string.IsNullOrWhiteSpace(parsed.Status)) return false;
            }
            else if (parsed.EventName == ExecutionEventNames.ApprovalRequested)
            {
                if (parsed.ApprovalId is not { } approvalId || approvalId == Guid.Empty || string.IsNullOrWhiteSpace(parsed.ToolName))
                    return false;
            }
            else
            {
                return false;
            }

            message = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
