using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Triagent.MockSystems;
using Xunit;

namespace Triagent.UnitTests;

public sealed class MockSystemsTests
{
    [Fact]
    public void Reset_recreates_expected_deterministic_tenant_counts()
    {
        var state = new MockSystemsState();
        state.Customers("acme-retail").Count.ShouldBe(50);
        state.Products("globex").Count.ShouldBe(20);
        state.Orders("globex").Count.ShouldBe(150);
        state.Subscriptions("acme-retail").Count.ShouldBe(40);
        var ids = state.Orders("acme-retail").Select(x => x.Id).ToArray();
        state.Reset();
        state.Orders("acme-retail").Select(x => x.Id).ShouldBe(ids);
        state.TenantNames.ShouldBe(["acme-retail", "globex"]);
    }

    [Fact]
    public async Task Billing_returns_original_response_and_records_duplicate_suppression()
    {
        await using var app = MockSystemsApi.Configure([], builder => builder.WebHost.UseTestServer());
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var firstRequest = new HttpRequestMessage(HttpMethod.Post, "/api/acme-retail/billing/orders/acme-retail-ord-003/refunds") { Content = JsonContent.Create(new { amount = 10m }) };
        firstRequest.Headers.Add("Idempotency-Key", "refund-case-001");
        using var first = await client.SendAsync(firstRequest);
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        var firstBody = await first.Content.ReadAsStringAsync();

        using var retryRequest = new HttpRequestMessage(HttpMethod.Post, "/api/acme-retail/billing/orders/acme-retail-ord-003/refunds") { Content = JsonContent.Create(new { amount = 10m }) };
        retryRequest.Headers.Add("Idempotency-Key", "refund-case-001");
        using var retry = await client.SendAsync(retryRequest);
        retry.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await retry.Content.ReadAsStringAsync()).ShouldBe(firstBody);
        var state = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/admin/state");
        state.GetProperty("duplicateSuppressed").GetInt64().ShouldBe(1);
    }

    [Fact]
    public async Task Admin_faults_reset_and_openapi_are_available()
    {
        await using var app = MockSystemsApi.Configure([], builder => builder.WebHost.UseTestServer());
        await app.StartAsync();
        using var client = app.GetTestClient();
        var faults = await client.PostAsJsonAsync("/admin/faults", new { latencyMs = 5, errorRate = 0, outage = true });
        faults.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/api/globex/crm/customers")).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await client.GetAsync("/admin/reset")).StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
        (await client.PostAsync("/admin/reset", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/openapi/v1.json")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/api/unknown/crm/customers")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
