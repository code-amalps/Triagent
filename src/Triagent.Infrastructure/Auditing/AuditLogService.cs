using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Triagent.Application.Auditing;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Auditing;

public sealed class AuditLogService(TriagentDbContext db, TimeProvider? timeProvider = null) : IAuditLog
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public void Write(AuditWriteRequest entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        RequireText(entry.ActorId, nameof(entry.ActorId));
        RequireText(entry.Action, nameof(entry.Action));
        RequireText(entry.EntityType, nameof(entry.EntityType));
        RequireText(entry.EntityId, nameof(entry.EntityId));
        RequireText(entry.CorrelationId, nameof(entry.CorrelationId));

        db.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.CreateVersion7(),
            OccurredAt = _timeProvider.GetUtcNow(),
            ActorType = entry.ActorType.ToString(),
            ActorId = entry.ActorId,
            Action = entry.Action,
            EntityType = entry.EntityType,
            EntityId = entry.EntityId,
            CorrelationId = entry.CorrelationId,
            ExecutionId = entry.ExecutionId,
            Reason = entry.Reason,
            InputHash = entry.InputHash,
            Summary = entry.Summary is { } summary
                ? JsonDocument.Parse(summary.GetRawText())
                : JsonDocument.Parse("{}")
        });
    }

    public async Task<AuditEventPage> ReadAsync(AuditEventFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.Page < 1 || filter.PageSize is < 1 or > 100 || filter.Page > int.MaxValue / filter.PageSize)
            throw new ArgumentOutOfRangeException(nameof(filter), "The audit page request is outside the supported range.");
        if (filter.FromUtc.HasValue && filter.ToUtc.HasValue && filter.FromUtc > filter.ToUtc)
            throw new ArgumentException("The audit start time must be before its end time.", nameof(filter));

        var query = db.AuditEvents.AsNoTracking();
        if (filter.ExecutionId.HasValue) query = query.Where(entry => entry.ExecutionId == filter.ExecutionId);
        if (!string.IsNullOrWhiteSpace(filter.CorrelationId)) query = query.Where(entry => entry.CorrelationId == filter.CorrelationId);
        if (!string.IsNullOrWhiteSpace(filter.EntityType)) query = query.Where(entry => entry.EntityType == filter.EntityType);
        if (!string.IsNullOrWhiteSpace(filter.EntityId)) query = query.Where(entry => entry.EntityId == filter.EntityId);
        if (filter.ActorType.HasValue) query = query.Where(entry => entry.ActorType == filter.ActorType.Value.ToString());
        if (filter.FromUtc.HasValue) query = query.Where(entry => entry.OccurredAt >= filter.FromUtc);
        if (filter.ToUtc.HasValue) query = query.Where(entry => entry.OccurredAt <= filter.ToUtc);

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(entry => entry.OccurredAt)
            .ThenByDescending(entry => entry.Id)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);
        var items = rows.Select(entry => new AuditEventRecord(
                entry.Id,
                entry.OccurredAt,
                entry.ActorType,
                entry.ActorId,
                entry.Action,
                entry.EntityType,
                entry.EntityId,
                entry.CorrelationId,
                entry.ExecutionId,
                entry.Reason,
                entry.InputHash,
                entry.Summary.RootElement.Clone()))
            .ToArray();

        return new AuditEventPage(items, total, filter.Page, filter.PageSize);
    }

    private static void RequireText(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Audit identity and event fields are required.", parameterName);
    }
}
