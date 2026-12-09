using Shouldly;
using Triagent.Infrastructure.Logging;
using Xunit;

namespace Triagent.UnitTests;

public sealed class LogRedactionPolicyTests
{
    [Theory]
    [InlineData("password")]
    [InlineData("api_key")]
    [InlineData("Authorization")]
    [InlineData("client-secret")]
    public void RedactsSensitiveProperties(string propertyName)
    {
        LogRedactionPolicy.Redact(propertyName, "synthetic-secret").ShouldBe(LogRedactionPolicy.RedactedValue);
    }

    [Fact]
    public void LeavesOrdinaryPropertiesUntouched()
    {
        LogRedactionPolicy.Redact("TicketId", "ticket-123").ShouldBe("ticket-123");
    }
}
