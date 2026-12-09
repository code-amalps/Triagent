using Microsoft.AspNetCore.Mvc;

namespace Triagent.Api.Errors;

public static class ApiProblemDetails
{
    public static IResult NotFound() => Results.Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: "Not Found",
        detail: "The requested resource was not found.");
}
