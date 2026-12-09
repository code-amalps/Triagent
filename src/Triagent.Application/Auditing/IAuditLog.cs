using System.Text.Json;

namespace Triagent.Application.Auditing;

public enum AuditActorType
{
    User,
    Agent,
    System
}

public sealed record AuditWriteRequest(
    AuditActorType ActorType,
    string ActorId,
    string Action,
    string EntityType,
    string EntityId,
    string CorrelationId,
    Guid? ExecutionId = null,
    string? Reason = null,
    string? InputHash = null,
    // Keep summaries minimal and redacted; never include credentials, tokens, or raw ticket content.
    JsonElement? Summary = null);

public sealed record AuditEventFilter(
    Guid? ExecutionId = null,
    string? CorrelationId = null,
    string? EntityType = null,
    string? EntityId = null,
    AuditActorType? ActorType = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    int Page = 1,
    int PageSize = 25);

public sealed record AuditEventRecord(
    Guid Id,
    DateTimeOffset OccurredAt,
    string ActorType,
    string ActorId,
    string Action,
    string EntityType,
    string EntityId,
    string CorrelationId,
    Guid? ExecutionId,
    string? Reason,
    string? InputHash,
    JsonElement Summary);

public sealed record AuditEventPage(IReadOnlyList<AuditEventRecord> Items, int Total, int Page, int PageSize);

public interface IAuditLog
{
    void Write(AuditWriteRequest entry);
    Task<AuditEventPage> ReadAsync(AuditEventFilter filter, CancellationToken cancellationToken = default);
}
