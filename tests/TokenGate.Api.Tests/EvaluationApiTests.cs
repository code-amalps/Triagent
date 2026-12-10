using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TokenGate.Api.Tests.Fixtures;
using TokenGate.Persistence;

namespace TokenGate.Api.Tests;

public sealed class EvaluationApiTests : IClassFixture<TokenGateApiFactory>
{
    private readonly TokenGateApiFactory _factory;
    private readonly HttpClient _client;

    public EvaluationApiTests(TokenGateApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);
    }

    [Fact]
    public async Task Feedback_round_trips_and_request_detail_exposes_payload_sections()
    {
        using var admin = CreateAdminClient();
        using var seed = await admin.PostAsync("/admin/v1/seed", null);
        seed.StatusCode.Should().Be(HttpStatusCode.OK);

        using var chat = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "tg-cheap",
                messages = new[] { new { role = "user", content = "Feedback test alice@example.com" } }
            })
        };
        chat.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);

        using var response = await _client.SendAsync(chat);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var requestId = response.Headers.GetValues("x-tg-request-id").Single();

        await WaitForRequestAsync(requestId);

        using var feedback = await _client.PostAsJsonAsync("/v1/feedback", new
        {
            requestId,
            rating = "up",
            comment = "Useful answer"
        });
        feedback.StatusCode.Should().Be(HttpStatusCode.Created);

        var detail = await admin.GetFromJsonAsync<JsonElement>($"/admin/v1/requests/{requestId}");
        detail.GetProperty("feedback").GetArrayLength().Should().Be(1);
        detail.GetProperty("feedback")[0].GetProperty("rating").GetString().Should().Be("up");
        detail.TryGetProperty("payload", out var payload).Should().BeTrue();
        detail.TryGetProperty("evaluations", out var evaluations).Should().BeTrue();
        evaluations.ValueKind.Should().Be(JsonValueKind.Array);

        if (payload.ValueKind == JsonValueKind.Object)
        {
            payload.GetProperty("promptRedacted").GetString().Should().Contain("[REDACTED:EMAIL]");
            payload.GetProperty("promptRedacted").GetString().Should().NotContain("alice@example.com");
        }
    }

    [Fact]
    public async Task Demo_seed_and_compare_return_two_variants_with_confidence_intervals()
    {
        using var admin = CreateAdminClient();
        using var seed = await admin.PostAsync("/admin/v1/seed", null);
        seed.StatusCode.Should().Be(HttpStatusCode.OK);

        using var demo = await admin.PostAsync("/admin/v1/evals/demo-seed", null);
        demo.StatusCode.Should().Be(HttpStatusCode.OK);
        var demoBody = await demo.Content.ReadFromJsonAsync<JsonElement>();
        demoBody.GetProperty("experimentId").GetString().Should().Be("homepage");

        var now = DateTimeOffset.UtcNow;
        var from = Uri.EscapeDataString(now.AddHours(-3).ToString("O"));
        var to = Uri.EscapeDataString(now.AddMinutes(5).ToString("O"));
        var compare = await admin.GetFromJsonAsync<JsonElement>(
            $"/admin/v1/evals/compare?experiment=homepage&from={from}&to={to}");

        var variants = compare.GetProperty("variants");
        variants.GetArrayLength().Should().Be(2);
        var small = variants.EnumerateArray().Single(x => x.GetProperty("variant").GetString() == "mock-small");
        var large = variants.EnumerateArray().Single(x => x.GetProperty("variant").GetString() == "mock-large");

        small.GetProperty("meanScore").GetDouble()
            .Should().BeLessThan(large.GetProperty("meanScore").GetDouble());
        small.GetProperty("ciLower").GetDouble().Should().BeLessThanOrEqualTo(
            small.GetProperty("meanScore").GetDouble());
        large.GetProperty("ciUpper").GetDouble().Should().BeGreaterThanOrEqualTo(
            large.GetProperty("meanScore").GetDouble());
        small.GetProperty("scoreDistribution").GetArrayLength().Should().Be(5);
        small.GetProperty("worstExamples").GetArrayLength().Should().BeGreaterThan(0);

        using var runs = await admin.GetAsync("/admin/v1/evals/runs");
        runs.StatusCode.Should().Be(HttpStatusCode.OK);
        var runsBody = await runs.Content.ReadFromJsonAsync<JsonElement>();
        runsBody.GetProperty("data").GetArrayLength().Should().BeGreaterThan(0);
    }

    private HttpClient CreateAdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.AdminKey);
        return client;
    }

    private async Task WaitForRequestAsync(string requestId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
            if (await db.Requests.AsNoTracking().AnyAsync(x => x.Id == requestId))
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new Xunit.Sdk.XunitException($"Timed out waiting for request {requestId} to be persisted.");
    }
}
