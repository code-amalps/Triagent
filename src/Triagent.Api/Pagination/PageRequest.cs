using FluentValidation;

namespace Triagent.Api.Pagination;

public sealed record PageRequest(int Page = 1, int PageSize = 25);

public sealed record PageResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

public sealed class PageRequestValidator : AbstractValidator<PageRequest>
{
    public PageRequestValidator()
    {
        RuleFor(request => request.Page).GreaterThanOrEqualTo(1);
        RuleFor(request => request.PageSize).InclusiveBetween(1, 100);
        RuleFor(request => request.Page)
            .Must((request, page) => page <= int.MaxValue / Math.Clamp(request.PageSize, 1, 100))
            .WithMessage("The requested page is too large.");
    }
}
