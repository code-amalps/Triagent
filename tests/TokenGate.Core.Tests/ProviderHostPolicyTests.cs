using FluentAssertions;
using TokenGate.Core.Configuration;
using TokenGate.Core.Routing;

namespace TokenGate.Core.Tests;

public sealed class ProviderHostPolicyTests
{
    private static readonly string[] Allowed =
    [
        "api.openai.com",
        "*.openai.azure.com",
        "localhost",
        "127.0.0.1"
    ];

    [Theory]
    [InlineData("https://api.openai.com/v1")]
    [InlineData("https://contoso.openai.azure.com/openai/deployments/x")]
    [InlineData("http://localhost:11434/v1")]
    [InlineData("http://127.0.0.1:8080/v1")]
    public void Allowed_hosts_pass(string url)
    {
        ProviderHostPolicy.IsAllowed(url, Allowed).Should().BeTrue();
    }

    [Theory]
    [InlineData("https://evil.example.com/v1")]
    [InlineData("http://api.openai.com/v1")]
    [InlineData("https://openai.azure.com/v1")]
    [InlineData("file:///etc/passwd")]
    [InlineData("not a url")]
    public void Unlisted_or_unsafe_hosts_fail(string url)
    {
        ProviderHostPolicy.IsAllowed(url, Allowed).Should().BeFalse();
    }

    [Fact]
    public void Empty_allowlist_keeps_backward_compatibility()
    {
        ProviderHostPolicy.IsAllowed("https://anything.example.com/v1", []).Should().BeTrue();
    }

    [Fact]
    public void Routing_validation_reports_a_disallowed_deployment_endpoint()
    {
        var options = new RoutingOptions
        {
            Deployments = new Dictionary<string, DeploymentConfig>(StringComparer.OrdinalIgnoreCase)
            {
                ["custom"] = new()
                {
                    Provider = "openai",
                    BaseUrl = "https://evil.example.com/v1",
                    TimeoutSeconds = 30
                }
            }
        };

        var errors = RoutingConfigValidator.Validate(options, Allowed);

        errors.Should().Contain(error => error.Contains("Providers:AllowedHosts", StringComparison.Ordinal));
    }
}
