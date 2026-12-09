using FluentValidation;
using Triagent.Application.Auditing;

namespace Triagent.Api.Auditing;

public sealed record AuditEventsQuery(
    int Page = 1,
    int PageSize = 25,
    Guid? ExecutionId = null,
    string? CorrelationId = null,
    string? EntityType = null,
    string? EntityId = null,
    string? ActorType = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null)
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
