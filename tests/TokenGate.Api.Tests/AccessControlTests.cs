using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Api.Tests.Fixtures;

namespace TokenGate.Api.Tests;

public sealed class AccessControlTests : IDisposable
{
    private readonly TokenGateApiFactory _factory;
    private readonly HttpClient _admin;

    public AccessControlTests()
    {
        _factory = new TokenGateApiFactory();
        _admin = _factory.CreateClient();
        _admin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.AdminKey);
    }

    [Fact]
    public async Task Anonymous_requests_cannot_reach_admin_endpoints()
    {
        using var anonymous = _factory.CreateClient();

        using var keys = await anonymous.GetAsync("/admin/v1/keys");
        using var audit = await anonymous.GetAsync("/admin/v1/audit");
        using var runtime = await anonymous.GetAsync("/admin/v1/runtime");

        keys.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        audit.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        runtime.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Viewer_keys_read_but_cannot_mutate_or_call_the_gateway()
    {
        await EnsureSeededAsync();
        var viewer = await CreateViewerKeyAsync();
        var viewerKey = viewer.GetProperty("key").GetString()!;

        using var viewerClient = CreateClient(viewerKey);
        using var summary = await viewerClient.GetAsync("/admin/v1/usage/summary");
        using var keys = await viewerClient.GetAsync("/admin/v1/keys");
        using var audit = await viewerClient.GetAsync("/admin/v1/audit");
        using var createKey = await viewerClient.PostAsJsonAsync("/admin/v1/keys", new
        {
            defaultApp = "viewer-attempt",
            role = "viewer"
        });
        using var purge = await viewerClient.PostAsync("/admin/v1/cache/purge", null);
        using var seed = await viewerClient.PostAsync("/admin/v1/seed", null);
        using var budget = await viewerClient.PostAsJsonAsync("/admin/v1/budgets", new
        {
            monthlyUsd = 10m,
            softPercent = 80
        });
        using var routing = await viewerClient.PutAsJsonAsync("/admin/v1/routing", new { });
        using var chat = await viewerClient.PostAsJsonAsync("/v1/chat/completions", new
        {
            model = "tg-cheap",
            messages = new[] { new { role = "user", content = "viewer should not spend" } }
        });

        summary.StatusCode.Should().Be(HttpStatusCode.OK);
        keys.StatusCode.Should().Be(HttpStatusCode.OK);
        audit.StatusCode.Should().Be(HttpStatusCode.OK);
        createKey.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        purge.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        seed.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        budget.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        routing.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        chat.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Gateway_keys_cannot_reach_admin_endpoints()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/admin/v1/keys");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);

        using var response = await _admin.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Creating_a_key_reveals_the_secret_once_and_lists_role_and_last_use()
    {
        await EnsureSeededAsync();
        var created = await CreateKeyAsync("admin", "reveal-app");

        created.GetProperty("key").GetString().Should().StartWith("tg_admin_");
        created.GetProperty("role").GetString().Should().Be("admin");
        (created.TryGetProperty("lastUsedAt", out var createdLastUsed)
                ? createdLastUsed.ValueKind
                : JsonValueKind.Null)
            .Should()
            .Be(JsonValueKind.Null);

        var key = created.GetProperty("key").GetString()!;
        using var newKeyClient = CreateClient(key);
        using var whoami = await newKeyClient.GetAsync("/admin/v1/auth/whoami");
        whoami.StatusCode.Should().Be(HttpStatusCode.OK);
        var profile = await whoami.Content.ReadFromJsonAsync<JsonElement>();
        profile.GetProperty("role").GetString().Should().Be("admin");

        var keys = await _admin.GetFromJsonAsync<JsonElement>("/admin/v1/keys");
        var row = keys.GetProperty("data")
            .EnumerateArray()
            .Single(x => x.GetProperty("id").GetString() == created.GetProperty("id").GetString());

        row.TryGetProperty("key", out _).Should().BeFalse();
        row.GetProperty("role").GetString().Should().Be("admin");
        row.GetProperty("lastUsedAt").ValueKind.Should().Be(JsonValueKind.String);
    }

    [Fact]
    public async Task Tenant_and_team_crud_is_scoped_and_audited()
    {
        using var created = await _admin.PostAsJsonAsync("/admin/v1/tenants", new
        {
            name = "Audit tenant",
            teamName = "Audit team"
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var tenant = await created.Content.ReadFromJsonAsync<JsonElement>();
        var tenantId = tenant.GetProperty("id").GetString()!;
        var teamId = tenant.GetProperty("team").GetProperty("id").GetString()!;

        using var renamed = await _admin.PatchAsJsonAsync($"/admin/v1/tenants/{tenantId}", new
        {
            name = "Audit tenant renamed"
        });
        renamed.StatusCode.Should().Be(HttpStatusCode.OK);

        using var renameTeam = await _admin.PatchAsJsonAsync($"/admin/v1/teams/{teamId}", new
        {
            name = "Audit team renamed"
        });
        renameTeam.StatusCode.Should().Be(HttpStatusCode.OK);

        using var deleteTeam = await _admin.DeleteAsync($"/admin/v1/teams/{teamId}");
        deleteTeam.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var deleteTenant = await _admin.DeleteAsync($"/admin/v1/tenants/{tenantId}");
        deleteTenant.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var audit = await _admin.GetFromJsonAsync<JsonElement>("/admin/v1/audit?limit=100");
        var actions = Actions(audit);
        actions.Should().Contain("tenant.create");
        actions.Should().Contain("tenant.update");
        actions.Should().Contain("team.update");
        actions.Should().Contain("team.delete");
        actions.Should().Contain("tenant.delete");
    }

    [Fact]
    public async Task A_tenant_with_keys_or_requests_cannot_be_deleted()
    {
        using var seeded = await _admin.PostAsync("/admin/v1/seed", null);
        seeded.StatusCode.Should().Be(HttpStatusCode.OK);

        using var response = await _admin.DeleteAsync(
            $"/admin/v1/tenants/{TokenGateApiFactory.TenantId}");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("error").GetString().Should().Be("tenant_in_use");
    }

    [Fact]
    public async Task Every_admin_mutation_writes_an_audit_entry()
    {
        using (var seeded = await _admin.PostAsync("/admin/v1/seed", null))
        {
            seeded.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var key = await CreateKeyAsync("viewer", "audit-viewer");
        var keyId = key.GetProperty("id").GetString()!;

        using (var revoke = await _admin.DeleteAsync($"/admin/v1/keys/{keyId}"))
        {
            revoke.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        using (var price = await _admin.PostAsJsonAsync("/admin/v1/pricing", new
        {
            deployment = "audit-model",
            inPer1MUsd = 0.2m,
            outPer1MUsd = 0.8m,
            cachedInPer1MUsd = 0.05m
        }))
        {
            price.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var budgetResponse = await _admin.PostAsJsonAsync("/admin/v1/budgets", new
        {
            app = "audit-app",
            monthlyUsd = 25m,
            softPercent = 80
        });
        budgetResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var budget = await budgetResponse.Content.ReadFromJsonAsync<JsonElement>();
        var budgetId = budget.GetProperty("id").GetString()!;

        using (var update = await _admin.PatchAsJsonAsync($"/admin/v1/budgets/{budgetId}", new
        {
            monthlyUsd = 30m
        }))
        {
            update.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var routing = await _admin.GetFromJsonAsync<JsonElement>("/admin/v1/routing");
        var config = routing.GetProperty("config").GetRawText();
        using (var update = await _admin.PutAsync(
            "/admin/v1/routing?comment=audit-test",
            new StringContent(config, System.Text.Encoding.UTF8, "application/json")))
        {
            update.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using (var purge = await _admin.PostAsync("/admin/v1/cache/purge", null))
        {
            purge.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var audit = await _admin.GetFromJsonAsync<JsonElement>("/admin/v1/audit?limit=200");
        var actions = Actions(audit);

        actions.Should().Contain(new[]
        {
            "seed.run",
            "key.create",
            "key.revoke",
            "pricing.create",
            "budget.create",
            "budget.update",
            "routing.update",
            "cache.purge"
        });
    }

    private async Task<JsonElement> CreateViewerKeyAsync() =>
        await CreateKeyAsync("viewer", "viewer-app");

    private async Task EnsureSeededAsync()
    {
        using var response = await _admin.PostAsync("/admin/v1/seed", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<JsonElement> CreateKeyAsync(string role, string app)
    {
        using var response = await _admin.PostAsJsonAsync("/admin/v1/keys", new
        {
            tenantId = TokenGateApiFactory.TenantId,
            defaultApp = app,
            role
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private HttpClient CreateClient(string key)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    private static IReadOnlyList<string> Actions(JsonElement audit) =>
        audit.GetProperty("data")
            .EnumerateArray()
            .Select(x => x.GetProperty("action").GetString()!)
            .ToList();

    public void Dispose()
    {
        _admin.Dispose();
        _factory.Dispose();
    }
}
