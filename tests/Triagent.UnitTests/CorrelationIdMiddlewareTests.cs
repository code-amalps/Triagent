using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Triagent.Api.Middleware;
using Triagent.Infrastructure.Telemetry;
using Xunit;

namespace Triagent.UnitTests;

public sealed class CorrelationIdMiddlewareTests
{
    [Fact]
    public async Task ReturnsValidIncomingCorrelationId()
    {
        using var telemetry = new TriagentTelemetry();
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Correlation-Id"] = "request-123.trace_01";
        var middleware = new CorrelationIdMiddleware(
            _ => Task.CompletedTask,
            NullLogger<CorrelationIdMiddleware>.Instance,
            telemetry);

        await middleware.InvokeAsync(context);

        context.Response.Headers["X-Correlation-Id"].ToString().ShouldBe("request-123.trace_01");
    }

    [Fact]
    public async Task ReplacesInvalidIncomingCorrelationId()
    {
        using var telemetry = new TriagentTelemetry();
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Correlation-Id"] = "bad\r\nheader";
        var middleware = new CorrelationIdMiddleware(
            _ => Task.CompletedTask,
            NullLogger<CorrelationIdMiddleware>.Instance,
            telemetry);

        await middleware.InvokeAsync(context);

        var correlationId = context.Response.Headers["X-Correlation-Id"].ToString();
        Guid.TryParseExact(correlationId, "N", out _).ShouldBeTrue();
        correlationId.ShouldNotBe("bad\r\nheader");
    }
}
