using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Api.Tests.Fixtures;

namespace TokenGate.Api.Tests;

public sealed class RuntimeAdminTests : IDisposable
{
    private readonly TokenGateApiFactory _factory;
    private readonly HttpClient _admin;

    public RuntimeAdminTests()
    {
        _factory = new TokenGateApiFactory();
        _admin = _factory.CreateClient();
        _admin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.AdminKey);
    }

    [Fact]
    public async Task Runtime_endpoint_reports_sanitized_configuration()
    {
        using var response = await _admin.GetAsync("/admin/v1/runtime");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var runtime = await response.Content.ReadFromJsonAsync<JsonElement>();

        runtime.GetProperty("cache").GetProperty("provider").GetString().Should().NotBeNullOrWhiteSpace();
        runtime.GetProperty("budgets").GetProperty("enabled").ValueKind.Should().BeOneOf(
            JsonValueKind.True,
            JsonValueKind.False);
        runtime.GetProperty("routing").GetProperty("deployments").GetArrayLength().Should().BePositive();
        runtime.GetProperty("providers").GetProperty("mock").GetBoolean().Should().BeTrue();
        runtime.GetProperty("payloadLogging").GetProperty("enabled").GetBoolean().Should().BeTrue();
        runtime.GetProperty("payloadLogging").GetProperty("retentionDays").GetInt32().Should().BePositive();
        runtime.GetProperty("evaluation").GetProperty("rubricVersion").GetString().Should().Be("v1");
        runtime.GetProperty("evaluation").GetProperty("judgeDeployment").GetString().Should().NotBeNullOrWhiteSpace();

        PropertyNames(runtime.GetProperty("cache")).Should().NotContain("connectionString");
        PropertyNames(runtime.GetProperty("providers")).Should().Contain("openAiCompat");
    }

    private static IEnumerable<string> PropertyNames(JsonElement element) =>
        element.EnumerateObject().Select(property => property.Name);

    [Fact]
    public async Task Runtime_endpoint_requires_admin_key()
    {
        using var anonymous = _factory.CreateClient();

        using var response = await anonymous.GetAsync("/admin/v1/runtime");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    public void Dispose()
    {
        _admin.Dispose();
        _factory.Dispose();
    }
}
