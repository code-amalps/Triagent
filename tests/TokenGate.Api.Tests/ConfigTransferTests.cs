using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Api.Tests.Fixtures;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Api.Tests;

public sealed class ConfigTransferTests : IDisposable
{
    private readonly TokenGateApiFactory _source;
    private readonly HttpClient _sourceAdmin;

    public ConfigTransferTests()
    {
        _source = new TokenGateApiFactory();
        _sourceAdmin = AdminClient(_source);
    }

    [Fact]
    public async Task Export_and_import_reproduce_routing_pricing_and_budgets()
    {
        await SeedSourceAsync();
        var bundle = await ExportAsync(_sourceAdmin);

        using var target = new TokenGateApiFactory();
        using var targetAdmin = AdminClient(target);

        using var import = await targetAdmin.PostAsync("/admin/v1/config/import", BundleContent(bundle));
        import.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await import.Content.ReadFromJsonAsync<JsonElement>();
        result.GetProperty("routingChanged").GetBoolean().Should().BeTrue();
        result.GetProperty("pricing").GetProperty("inserted").GetInt32().Should().Be(1);
        result.GetProperty("budgets").GetProperty("inserted").GetInt32().Should().Be(1);

        var routing = await targetAdmin.GetFromJsonAsync<JsonElement>("/admin/v1/routing");
        routing.GetProperty("config").GetProperty("aliases").TryGetProperty("tg-config-transfer", out _)
            .Should().BeTrue();

        var pricing = await targetAdmin.GetFromJsonAsync<JsonElement>("/admin/v1/pricing");
        pricing.GetProperty("data").EnumerateArray()
            .Should().Contain(row => row.GetProperty("deployment").GetString() == "tg-config-transfer");

        var budgets = await targetAdmin.GetFromJsonAsync<JsonElement>("/admin/v1/budgets");
        budgets.GetProperty("data").EnumerateArray()
            .Should().Contain(row => row.GetProperty("monthlyUsd").GetDecimal() == 25m);
    }

    [Fact]
    public async Task Import_is_idempotent_and_a_dry_run_does_not_mutate()
    {
        await SeedSourceAsync();
        var bundle = await ExportAsync(_sourceAdmin);

        using var target = new TokenGateApiFactory();
        using var targetAdmin = AdminClient(target);

        using var dryRun = await targetAdmin.PostAsync(
            "/admin/v1/config/import?dryRun=true",
            BundleContent(bundle));
        dryRun.StatusCode.Should().Be(HttpStatusCode.OK);
        var preview = await dryRun.Content.ReadFromJsonAsync<JsonElement>();
        preview.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        preview.GetProperty("pricing").GetProperty("inserted").GetInt32().Should().Be(1);

        var before = await targetAdmin.GetFromJsonAsync<JsonElement>("/admin/v1/pricing");
        before.GetProperty("data").GetArrayLength().Should().Be(0);

        using var first = await targetAdmin.PostAsync("/admin/v1/config/import", BundleContent(bundle));
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstResult = await first.Content.ReadFromJsonAsync<JsonElement>();
        firstResult.GetProperty("pricing").GetProperty("inserted").GetInt32().Should().Be(1);

        using var second = await targetAdmin.PostAsync("/admin/v1/config/import", BundleContent(bundle));
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var secondResult = await second.Content.ReadFromJsonAsync<JsonElement>();
        secondResult.GetProperty("routingChanged").GetBoolean().Should().BeFalse();
        secondResult.GetProperty("pricing").GetProperty("inserted").GetInt32().Should().Be(0);
        secondResult.GetProperty("pricing").GetProperty("skipped").GetInt32().Should().Be(1);
        secondResult.GetProperty("budgets").GetProperty("inserted").GetInt32().Should().Be(0);

        var pricing = await targetAdmin.GetFromJsonAsync<JsonElement>("/admin/v1/pricing");
        pricing.GetProperty("data").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task An_invalid_bundle_is_rejected_without_changes()
    {
        using var target = new TokenGateApiFactory();
        using var targetAdmin = AdminClient(target);

        var payload = new
        {
            format = "not-tokengate",
            formatVersion = 99,
            pricing = new[] { new { deployment = "", inPer1MUsd = -1m, outPer1MUsd = 0m } },
            budgets = new[]
            {
                new { tenantId = "", monthlyUsd = 0m, softPercent = 150 },
                new { tenantId = "", monthlyUsd = 0m, softPercent = 150 }
            }
        };

        using var import = await targetAdmin.PostAsync(
            "/admin/v1/config/import",
            JsonContent.Create(payload));
        import.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await import.Content.ReadFromJsonAsync<JsonElement>();
        error.GetProperty("error").GetString().Should().Be("invalid_config_bundle");
        error.GetProperty("errors").GetArrayLength().Should().BeGreaterThan(2);

        var pricing = await targetAdmin.GetFromJsonAsync<JsonElement>("/admin/v1/pricing");
        pricing.GetProperty("data").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_tenant_key_cannot_export_or_import_the_admin_config()
    {
        using var tenant = _source.CreateClient();
        tenant.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);

        using var export = await tenant.GetAsync("/admin/v1/config/export");
        export.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var import = await tenant.PostAsync(
            "/admin/v1/config/import",
            BundleContent(await ExportAsync(_sourceAdmin)));
        import.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private async Task SeedSourceAsync()
    {
        var routing = await _sourceAdmin.GetFromJsonAsync<JsonElement>("/admin/v1/routing");
        var config = routing.GetProperty("config").Deserialize<RoutingOptions>(JsonDefaults.Api)!;
        config.Aliases["tg-config-transfer"] = new AliasConfig { Chain = ["mock-small"] };

        using var put = await _sourceAdmin.PutAsJsonAsync("/admin/v1/routing?comment=config-transfer", config);
        put.StatusCode.Should().Be(HttpStatusCode.OK);

        using var price = await _sourceAdmin.PostAsJsonAsync("/admin/v1/pricing", new
        {
            deployment = "tg-config-transfer",
            inPer1MUsd = 0.15m,
            outPer1MUsd = 0.6m,
            cachedInPer1MUsd = 0.075m
        });
        price.StatusCode.Should().Be(HttpStatusCode.Created);

        using var budget = await _sourceAdmin.PostAsJsonAsync("/admin/v1/budgets", new
        {
            monthlyUsd = 25m,
            softPercent = 80,
            hardLimit = false
        });
        budget.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    private static async Task<JsonElement> ExportAsync(HttpClient admin)
    {
        using var response = await admin.GetAsync("/admin/v1/config/export");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static StringContent BundleContent(JsonElement bundle) =>
        new(bundle.GetRawText(), Encoding.UTF8, "application/json");

    private static HttpClient AdminClient(TokenGateApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.AdminKey);
        return client;
    }

    public void Dispose()
    {
        _sourceAdmin.Dispose();
        _source.Dispose();
    }
}
