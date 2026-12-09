using System.Net;
using System.Net.Http.Json;
using FluentValidation;
using FluentValidation.TestHelper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Triagent.Api.Authentication;
using Triagent.Api.Errors;
using Triagent.Api.Middleware;
using Triagent.Api.Pagination;
using Triagent.Api.Validation;
using Triagent.Infrastructure.Telemetry;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ApiBehaviorTests
{
    [Fact]
    public async Task Not_found_and_unhandled_errors_return_problem_details_with_correlation()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
            context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.Response.Headers["X-Correlation-Id"].ToString();
            if (context.ProblemDetails.Status == 404) context.ProblemDetails.Detail ??= "The requested resource was not found.";
        });
        builder.Services.AddExceptionHandler<ApiExceptionHandler>();
        builder.Services.AddSingleton<TriagentTelemetry>();
        builder.Services.AddScoped<IValidator<LoginRequest>, LoginRequestValidator>();
        builder.Services.AddScoped(typeof(ValidationEndpointFilter<>));
        await using var app = builder.Build();
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.MapGet("/failure", async (HttpContext _) =>
        {
            await Task.Yield();
            throw new InvalidOperationException("synthetic confidential diagnostic");
        });
        app.MapPost("/validated", (LoginRequest _) => Results.Ok())
            .AddEndpointFilter<ValidationEndpointFilter<LoginRequest>>();
        app.MapGet("/foreign-resource", () => ApiProblemDetails.NotFound());
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Correlation-Id", "api-behavior-test");

        var missing = await client.GetAsync("/missing-route");
        var foreign = await client.GetAsync("/foreign-resource");
        var failure = await client.GetAsync("/failure");
        var invalidRequest = await client.PostAsJsonAsync("/validated", new LoginRequest("bad", "", "Bad Slug"));
        var missingBody = await missing.Content.ReadFromJsonAsync<ProblemDocument>();
        var foreignBody = await foreign.Content.ReadFromJsonAsync<ProblemDocument>();
        var failureBody = await failure.Content.ReadAsStringAsync();

        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missing.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        missingBody!.Detail.ShouldBe("The requested resource was not found.");
        missingBody.CorrelationId.ShouldBe("api-behavior-test");
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        foreignBody!.Detail.ShouldBe(missingBody.Detail);
        failure.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        failure.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        failureBody.ShouldNotContain("synthetic confidential diagnostic");
        invalidRequest.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        invalidRequest.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task Fluent_validation_checks_login_and_page_requests()
    {
        var login = await new LoginRequestValidator().TestValidateAsync(new LoginRequest("bad", "", "Bad Slug"));
        login.ShouldHaveValidationErrorFor(request => request.Email);
        login.ShouldHaveValidationErrorFor(request => request.Password);
        login.ShouldHaveValidationErrorFor(request => request.TenantSlug);

        var pages = new PageRequestValidator();
        (await pages.TestValidateAsync(new PageRequest())).ShouldNotHaveAnyValidationErrors();
        var invalidPage = await pages.TestValidateAsync(new PageRequest(0, 101));
        invalidPage.ShouldHaveValidationErrorFor(request => request.Page);
        invalidPage.ShouldHaveValidationErrorFor(request => request.PageSize);
    }

    [Fact]
    public async Task Pagination_returns_total_and_requested_window()
    {
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<PagingDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var db = new PagingDbContext(options);
        db.Rows.AddRange(Enumerable.Range(1, 7).Select(value => new PagingRow { Id = value }));
        await db.SaveChangesAsync();

        var result = await db.Rows.OrderBy(row => row.Id).PaginateAsync(new PageRequest(2, 3));

        result.Total.ShouldBe(7);
        result.Page.ShouldBe(2);
        result.PageSize.ShouldBe(3);
        result.Items.Select(row => row.Id).ShouldBe([4, 5, 6]);
    }

    private sealed record ProblemDocument(string? Title, string? Detail, string? TraceId, string? CorrelationId);
    private sealed class PagingRow { public int Id { get; set; } }
    private sealed class PagingDbContext(Microsoft.EntityFrameworkCore.DbContextOptions<PagingDbContext> options) : Microsoft.EntityFrameworkCore.DbContext(options)
    {
        public Microsoft.EntityFrameworkCore.DbSet<PagingRow> Rows => Set<PagingRow>();
    }
}
