using FluentAssertions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TokenGate.Api.Logging;
using TokenGate.Core.Auth;
using TokenGate.Core.Configuration;
using TokenGate.Core.Metering;
using TokenGate.Core.Models;
using TokenGate.Evaluation.Redaction;

namespace TokenGate.Evaluation.Tests;

public sealed class PayloadLoggerTests
{
    private static readonly GatewayPrincipal Principal = new(
        "key",
        "tenant",
        "team",
        "app",
        IsAdmin: false,
        AllowLogging: true,
        KeyPrefix: "tg_live_",
        IsViewer: false);

    private static PayloadLogger Create(
        IRequestPayloadWriter writer,
        PayloadLoggingOptions? options = null) =>
        new(
            new RegexRedactor(),
            Options.Create(options ?? new PayloadLoggingOptions()),
            writer);

    private static ChatRequest Request(string text) => new()
    {
        Model = "tg-auto",
        Messages = [ChatMessage.Text("user", text)]
    };

    [Fact]
    public void Captures_a_redacted_payload()
    {
        var writer = Substitute.For<IRequestPayloadWriter>();
        writer.TryEnqueue(Arg.Any<RequestPayloadRecord>()).Returns(true);
        var logger = Create(writer);

        logger.Capture(Principal, "request", Request("email alice@example.com"), "reply");

        writer.Received(1).TryEnqueue(Arg.Is<RequestPayloadRecord>(payload =>
            payload.RequestId == "request" &&
            payload.TenantId == "tenant" &&
            payload.PromptRedacted.Contains("[REDACTED:EMAIL]") &&
            !payload.PromptRedacted.Contains("alice@example.com") &&
            payload.ResponseRedacted == "reply" &&
            payload.RedactionCount == 1 &&
            payload.ExpiresAt > payload.CreatedAt));
    }

    [Fact]
    public void Does_not_capture_when_the_key_disallows_logging()
    {
        var writer = Substitute.For<IRequestPayloadWriter>();
        var logger = Create(writer);
        var principal = Principal with { AllowLogging = false };

        logger.Capture(principal, "request", Request("hello"), "reply");

        writer.DidNotReceiveWithAnyArgs().TryEnqueue(default!);
    }

    [Fact]
    public void Does_not_capture_when_global_logging_is_disabled()
    {
        var writer = Substitute.For<IRequestPayloadWriter>();
        var logger = Create(writer, new PayloadLoggingOptions { Enabled = false });

        logger.Capture(Principal, "request", Request("hello"), "reply");

        writer.DidNotReceiveWithAnyArgs().TryEnqueue(default!);
    }

    [Fact]
    public void Zero_sample_rate_skips_capture()
    {
        var writer = Substitute.For<IRequestPayloadWriter>();
        var logger = Create(writer, new PayloadLoggingOptions { SampleRate = 0 });

        logger.Capture(Principal, "request", Request("hello"), "reply");

        writer.DidNotReceiveWithAnyArgs().TryEnqueue(default!);
    }

    [Fact]
    public void Custom_patterns_are_applied_to_payloads()
    {
        var writer = Substitute.For<IRequestPayloadWriter>();
        writer.TryEnqueue(Arg.Any<RequestPayloadRecord>()).Returns(true);
        var logger = new PayloadLogger(
            new RegexRedactor([
                new CustomRedactionPattern { Name = "employee id", Pattern = @"EMP-\d{6}" }
            ]),
            Options.Create(new PayloadLoggingOptions()),
            writer);

        logger.Capture(Principal, "request", Request("employee EMP-123456"), null);

        writer.Received(1).TryEnqueue(Arg.Is<RequestPayloadRecord>(payload =>
            payload.PromptRedacted.Contains("[REDACTED:EMPLOYEE_ID]") &&
            payload.ResponseRedacted == null));
    }
}
