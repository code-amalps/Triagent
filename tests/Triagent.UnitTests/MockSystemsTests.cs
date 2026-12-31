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
    public async Task Helpdesk_and_email_writes_replay_by_idempotency_key_and_count_suppressed_duplicates()
    {
        await using var app = MockSystemsApi.Configure([], builder => builder.WebHost.UseTestServer());
        await app.StartAsync();
        using var client = app.GetTestClient();
        var state = app.Services.GetRequiredService<MockSystemsState>();
        var ticket = state.ImportTicket("acme-retail", "EXT-IDEM-1", "ana@example.test", "Synthetic idempotency ticket")!;

        async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpMethod method, string path, string key, object payload)
        {
            using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(payload) };
            request.Headers.Add("Idempotency-Key", key);
            using var response = await client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        var update = new { status = "Triaging", priority = "High", addTags = new[] { "vip" } };
        var firstUpdate = await SendAsync(HttpMethod.Put, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}", "unit-key-update", update);
        var replayUpdate = await SendAsync(HttpMethod.Put, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}", "unit-key-update", update);
        firstUpdate.Status.ShouldBe(HttpStatusCode.OK);
        replayUpdate.ShouldBe(firstUpdate);

        var note = new { body = "Unit note." };
        var firstNote = await SendAsync(HttpMethod.Post, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}/notes", "unit-key-note", note);
        var replayNote = await SendAsync(HttpMethod.Post, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}/notes", "unit-key-note", note);
        firstNote.Status.ShouldBe(HttpStatusCode.OK);
        replayNote.ShouldBe(firstNote);

        var reply = new { body = "Unit reply." };
        var firstReply = await SendAsync(HttpMethod.Post, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}/replies", "unit-key-reply", reply);
        var replayReply = await SendAsync(HttpMethod.Post, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}/replies", "unit-key-reply", reply);
        firstReply.Status.ShouldBe(HttpStatusCode.OK);
        replayReply.ShouldBe(firstReply);

        var email = new { to = "ana@example.test", subject = "Unit email", body = "Synthetic unit email." };
        var firstEmail = await SendAsync(HttpMethod.Post, "/api/acme-retail/email/send", "unit-key-email", email);
        var replayEmail = await SendAsync(HttpMethod.Post, "/api/acme-retail/email/send", "unit-key-email", email);
        firstEmail.Status.ShouldBe(HttpStatusCode.Accepted);
        replayEmail.ShouldBe(firstEmail);

        var stored = state.Tickets("acme-retail").Single(row => row.Id == ticket.Id);
        stored.Status.ShouldBe("Triaging");
        stored.Priority.ShouldBe("High");
        stored.Tags.ShouldBe(["vip"]);
        stored.Notes.ShouldBe(["Unit note."]);
        stored.Replies.ShouldBe(["Unit reply."]);
        state.Emails.Count.ShouldBe(1);
        state.DuplicateSuppressed.ShouldBe(4);

        var mismatched = await SendAsync(HttpMethod.Post, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}/notes", "unit-key-update", new { body = "Must not apply." });
        mismatched.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var tooLong = await SendAsync(HttpMethod.Put, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}", new string('k', 201), update);
        tooLong.Status.ShouldBe(HttpStatusCode.BadRequest);
        state.Tickets("acme-retail").Single(row => row.Id == ticket.Id).Notes.ShouldBe(["Unit note."]);
        state.DuplicateSuppressed.ShouldBe(4);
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
