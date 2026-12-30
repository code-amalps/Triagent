using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Triagent.Application.Auditing;

namespace Triagent.Api.Auditing;

public sealed record AuditEventsQuery(
    int Page = 1,
    int PageSize = 25,
    [property: FromQuery] Guid? ExecutionId = null,
    [property: FromQuery] string? CorrelationId = null,
    [property: FromQuery] string? EntityType = null,
    [property: FromQuery] string? EntityId = null,
    [property: FromQuery] string? ActorType = null,
    [property: FromQuery] DateTimeOffset? From = null,
    [property: FromQuery] DateTimeOffset? To = null)
{
    public AuditEventFilter ToFilter() => new(
        ExecutionId,
        CorrelationId,
        EntityType,
        EntityId,
        Enum.TryParse<AuditActorType>(ActorType, ignoreCase: true, out var actorType) ? actorType : null,
        From,
        To,
        Page,
        PageSize);
}

public sealed class AuditEventsQueryValidator : AbstractValidator<AuditEventsQuery>
{
    public AuditEventsQueryValidator()
    {
        RuleFor(query => query.Page).GreaterThanOrEqualTo(1);
        RuleFor(query => query.PageSize).InclusiveBetween(1, 100);
        RuleFor(query => query.Page).Must((query, page) => page <= int.MaxValue / Math.Clamp(query.PageSize, 1, 100))
            .WithMessage("The requested page is too large.");
        RuleFor(query => query.CorrelationId).MaximumLength(128);
        RuleFor(query => query.EntityType).MaximumLength(128);
        RuleFor(query => query.EntityId).MaximumLength(256);
        RuleFor(query => query.ActorType).Must(value => value is null || Enum.TryParse<AuditActorType>(value, ignoreCase: true, out _))
            .WithMessage("ActorType must be User, Agent, or System.");
        RuleFor(query => query).Must(query => !query.From.HasValue || !query.To.HasValue || query.From <= query.To)
            .WithMessage("From must be earlier than or equal to To.");
    }
}

/// <summary>
/// Filters for GET /audit-events/export. Same filters as GET /audit-events without pagination;
/// format defaults to csv and only csv is supported.
/// </summary>
public sealed record AuditEventsExportQuery(
    [property: FromQuery] string? Format = "csv",
    [property: FromQuery] Guid? ExecutionId = null,
    [property: FromQuery] string? CorrelationId = null,
    [property: FromQuery] string? EntityType = null,
    [property: FromQuery] string? EntityId = null,
    [property: FromQuery] string? ActorType = null,
    [property: FromQuery] DateTimeOffset? From = null,
    [property: FromQuery] DateTimeOffset? To = null)
{
    public const string CsvFormat = "csv";
    public const int ExportPageSize = 100;

    public AuditEventFilter ToFilter(int page) => new(
        ExecutionId,
        CorrelationId,
        EntityType,
        EntityId,
        Enum.TryParse<AuditActorType>(ActorType, ignoreCase: true, out var actorType) ? actorType : null,
        From,
        To,
        page,
        ExportPageSize);
}

public sealed class AuditEventsExportQueryValidator : AbstractValidator<AuditEventsExportQuery>
{
    public AuditEventsExportQueryValidator()
    {
        RuleFor(query => query.Format).Must(value => string.IsNullOrWhiteSpace(value) ||
                string.Equals(value.Trim(), AuditEventsExportQuery.CsvFormat, StringComparison.OrdinalIgnoreCase))
            .WithMessage("Format must be csv.");
        RuleFor(query => query.CorrelationId).MaximumLength(128);
        RuleFor(query => query.EntityType).MaximumLength(128);
        RuleFor(query => query.EntityId).MaximumLength(256);
        RuleFor(query => query.ActorType).Must(value => value is null || Enum.TryParse<AuditActorType>(value, ignoreCase: true, out _))
            .WithMessage("ActorType must be User, Agent, or System.");
        RuleFor(query => query).Must(query => !query.From.HasValue || !query.To.HasValue || query.From <= query.To)
            .WithMessage("From must be earlier than or equal to To.");
    }
}
