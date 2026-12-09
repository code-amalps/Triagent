using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Api.Tests.Fixtures;

namespace TokenGate.Api.Tests;

public sealed class SetupTests : IDisposable
{
    private readonly TokenGateApiFactory _factory;

    public SetupTests()
    {
        _factory = TokenGateApiFactory.CreateWithOverrides(new Dictionary<string, string?>
        {
            ["Auth:DevAdminKey"] = string.Empty,
            ["Auth:DevTenantKey"] = string.Empty
        });
    }

    [Fact]
    public async Task Setup_runs_once_and_issues_a_working_admin_key()
    {
        using var anonymous = _factory.CreateClient();

        var status = await anonymous.GetFromJsonAsync<JsonElement>("/admin/v1/setup/status");
        status.GetProperty("required").GetBoolean().Should().BeTrue();

        using var invalid = await anonymous.PostAsJsonAsync("/admin/v1/setup", new { tenantName = "  " });
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var created = await anonymous.PostAsJsonAsync("/admin/v1/setup", new
        {
            tenantName = "Acme",
            teamName = "Platform"
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        var setup = await created.Content.ReadFromJsonAsync<JsonElement>();
        var key = setup.GetProperty("key").GetString();
        key.Should().NotBeNullOrWhiteSpace();
        key.Should().StartWith("tg_admin_");
        setup.GetProperty("sample").GetProperty("curl").GetString().Should().Contain("/v1/chat/completions");
        setup.GetProperty("sample").GetProperty("python").GetString().Should().Contain("OpenAI(");

        var after = await anonymous.GetFromJsonAsync<JsonElement>("/admin/v1/setup/status");
        after.GetProperty("required").GetBoolean().Should().BeFalse();

        using var second = await anonymous.PostAsJsonAsync("/admin/v1/setup", new { tenantName = "Again" });
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var admin = _factory.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var whoami = await admin.GetAsync("/admin/v1/auth/whoami");
        whoami.StatusCode.Should().Be(HttpStatusCode.OK);
        var profile = await whoami.Content.ReadFromJsonAsync<JsonElement>();
        profile.GetProperty("role").GetString().Should().Be("admin");

        var audit = await admin.GetFromJsonAsync<JsonElement>("/admin/v1/audit");
        audit.GetProperty("data")
            .EnumerateArray()
            .Select(x => x.GetProperty("action").GetString())
            .Should()
            .Contain("setup.complete");
    }

    [Fact]
    public async Task The_setup_wizard_is_not_required_when_a_dev_admin_key_is_configured()
    {
        using var factory = new TokenGateApiFactory();
        using var client = factory.CreateClient();

        var status = await client.GetFromJsonAsync<JsonElement>("/admin/v1/setup/status");

        status.GetProperty("required").GetBoolean().Should().BeFalse();
        status.GetProperty("devKeyAvailable").GetBoolean().Should().BeTrue();
    }

    public void Dispose() => _factory.Dispose();
}
