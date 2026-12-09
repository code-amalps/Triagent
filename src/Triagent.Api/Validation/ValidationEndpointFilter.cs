using FluentValidation;

namespace Triagent.Api.Validation;

public sealed class ValidationEndpointFilter<TRequest> : IEndpointFilter where TRequest : notnull
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var request = context.Arguments.OfType<TRequest>().FirstOrDefault();
        if (request is null) return await next(context);

        var validators = context.HttpContext.RequestServices.GetServices<IValidator<TRequest>>();
        var failures = new List<FluentValidation.Results.ValidationFailure>();
        foreach (var validator in validators)
        {
            var result = await validator.ValidateAsync(request, context.HttpContext.RequestAborted);
            failures.AddRange(result.Errors);
        }

        if (failures.Count == 0) return await next(context);
        var errors = failures
            .GroupBy(failure => failure.PropertyName)
            .ToDictionary(group => group.Key, group => group.Select(failure => failure.ErrorMessage).Distinct().ToArray());
        return Results.ValidationProblem(errors, title: "One or more validation errors occurred.");
    }
}
