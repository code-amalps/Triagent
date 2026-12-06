using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Api.Tests.Fixtures;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Api.Tests;

public sealed class RoutingAdminTests : IDisposable
{
    private readonly TokenGateApiFactory _factory;
    private readonly HttpClient _admin;

    public RoutingAdminTests()
    {
        _factory = new TokenGateApiFactory();
        _admin = _factory.CreateClient();
        _admin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.AdminKey);
    }

    [Fact]
    public async Task Updating_routing_persists_a_new_version_and_applies_it()
    {
        var initial = await _admin.GetFromJsonAsync<JsonElement>("/admin/v1/routing");
        var initialVersion = initial.GetProperty("version").GetInt64();
        var config = initial.GetProperty("config").Deserialize<RoutingOptions>(JsonDefaults.Api)!;

        config.Aliases["tg-admin-test"] = new AliasConfig { Chain = ["mock-small"] };

        using var put = await _admin.PutAsJsonAsync("/admin/v1/routing?comment=admin-test", config);
        put.StatusCode.Should().Be(HttpStatusCode.OK);

        var updated = await put.Content.ReadFromJsonAsync<JsonElement>();
        updated.GetProperty("version").GetInt64().Should().Be(initialVersion + 1);

        var current = await _admin.GetFromJsonAsync<JsonElement>("/admin/v1/routing");
        current.GetProperty("version").GetInt64().Should().Be(initialVersion + 1);
        current.GetProperty("config").GetProperty("aliases").TryGetProperty("tg-admin-test", out _)
            .Should().BeTrue();

        var versions = await _admin.GetFromJsonAsync<JsonElement>("/admin/v1/routing/versions");
        versions.GetProperty("data").EnumerateArray()
            .Should().Contain(row => row.GetProperty("version").GetInt64() == initialVersion + 1);

        var stored = await _admin.GetFromJsonAsync<JsonElement>(
            $"/admin/v1/routing/versions/{initialVersion + 1}");
        stored.GetProperty("config").GetProperty("aliases").TryGetProperty("tg-admin-test", out _)
            .Should().BeTrue();
    }

    [Fact]
    public async Task An_invalid_config_is_rejected_without_bumping_the_version()
    {
        var initial = await _admin.GetFromJsonAsync<JsonElement>("/admin/v1/routing");
        var initialVersion = initial.GetProperty("version").GetInt64();

        using var put = await _admin.PutAsJsonAsync("/admin/v1/routing", new RoutingOptions());
        put.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var current = await _admin.GetFromJsonAsync<JsonElement>("/admin/v1/routing");
        current.GetProperty("version").GetInt64().Should().Be(initialVersion);
    }

    [Fact]
    public async Task A_tenant_key_cannot_update_routing()
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/admin/v1/routing")
        {
            Content = JsonContent.Create(new RoutingOptions())
        };
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);

        using var response = await _admin.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    public void Dispose()
    {
        _admin.Dispose();
        _factory.Dispose();
    }
}
