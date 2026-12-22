using System.Security.Cryptography;
using System.Text.Json;
using Shouldly;
using Triagent.Api.Resources;
using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Logging;
using Xunit;

namespace Triagent.IntegrationTests.Security;

public sealed class ConnectorCredentialProtectionTests
{
    [Fact]
    public void Sec060_credentials_are_encrypted_with_random_nonce_and_are_bound_to_tenant_and_connector_context()
    {
        using var protector = new AesGcmConnectorCredentialProtector(CreateKey());
        const string canary = "CANARY-SECRET-triagent-credentials";
        var first = protector.Protect(canary, "tenant-a:connector-1");
        var second = protector.Protect(canary, "tenant-a:connector-1");
        first.ShouldNotBe(second);
        Convert.ToBase64String(first).ShouldNotContain(canary);
        protector.Unprotect(first, "tenant-a:connector-1").ShouldBe(canary);
        Should.Throw<CryptographicException>(() => protector.Unprotect(first, "tenant-b:connector-1"));
        first[^1] ^= 0x7f;
        Should.Throw<CryptographicException>(() => protector.Unprotect(first, "tenant-a:connector-1"));
    }

    [Fact]
    public void Sec061_credential_key_must_be_exactly_32_bytes()
    {
        Should.Throw<ArgumentException>(() => new AesGcmConnectorCredentialProtector(Convert.ToBase64String(new byte[16])));
    }

    [Fact]
    public void Sec062_connector_response_is_write_only_and_sensitive_log_properties_are_redacted()
    {
        const string canary = "CANARY-SECRET-never-return";
        var response = new ConnectorEndpoints.ConnectorResponse(Guid.NewGuid(), "billing", "Demo Billing", "https://billing.example.test", "api_key", true, "healthy", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        var json = JsonSerializer.Serialize(response);
        json.ShouldNotContain("credentials", Case.Insensitive);
        json.ShouldNotContain(canary);
        LogRedactionPolicy.Redact("credential", canary).ShouldBe(LogRedactionPolicy.RedactedValue);
        LogRedactionPolicy.Redact("Encryption:Key", canary).ShouldBe(LogRedactionPolicy.RedactedValue);
        LogRedactionPolicy.Redact("encrypted_credentials", canary).ShouldBe(LogRedactionPolicy.RedactedValue);
    }

    private static string CreateKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
}
