using FluentValidation;
using Triagent.Api.Authentication;

namespace Triagent.Api.Validation;

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(request => request.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(request => request.Password).NotEmpty().MaximumLength(1024);
        RuleFor(request => request.TenantSlug)
            .NotEmpty()
            .MaximumLength(63)
            .Matches("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$");
    }
}
