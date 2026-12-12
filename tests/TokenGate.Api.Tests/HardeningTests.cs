using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Api.Tests.Fixtures;

namespace TokenGate.Api.Tests;

public sealed class HardeningTests
{
    private static HttpClient Client(TokenGateApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);
        return client;
    }

    private static StringContent ChatBody(string text = "Hello") =>
        new(
            JsonSerializer.Serialize(new
            {
                model = "tg-cheap",
                messages = new[] { new { role = "user", content = text } }
            }),
            Encoding.UTF8,
            "application/json");

    [Fact]
    public async Task Rate_limit_rejects_requests_after_the_burst()
    {
        using var factory = TokenGateApiFactory.CreateWithOverrides(new Dictionary<string, string?>
        {
            ["RateLimit:Enabled"] = "true",
            ["RateLimit:RequestsPerMinute"] = "6",
            ["RateLimit:Burst"] = "3"
        });
        var client = Client(factory);

        for (var index = 0; index < 3; index++)
        {
            var allowed = await client.PostAsync("/v1/chat/completions", ChatBody($"request {index}"));
            allowed.StatusCode.Should().Be(HttpStatusCode.OK);
            allowed.Headers.GetValues("x-ratelimit-limit-requests").Should().ContainSingle();
        }

        var rejected = await client.PostAsync("/v1/chat/completions", ChatBody("one too many"));
        rejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        rejected.Headers.RetryAfter.Should().NotBeNull();
        rejected.Headers.GetValues("x-ratelimit-remaining-requests").Should().Contain("0");

        using var body = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("error").GetProperty("code").GetString()
            .Should().Be("rate_limit_exceeded");
    }

    [Fact]
    public async Task Health_endpoints_are_not_rate_limited()
    {
        using var factory = TokenGateApiFactory.CreateWithOverrides(new Dictionary<string, string?>
        {
            ["RateLimit:Enabled"] = "true",
            ["RateLimit:RequestsPerMinute"] = "6",
            ["RateLimit:Burst"] = "1"
        });
        var client = factory.CreateClient();

        for (var index = 0; index < 5; index++)
        {
            (await client.GetAsync("/healthz")).StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Oversized_request_bodies_are_rejected_in_the_openai_envelope()
    {
        using var factory = TokenGateApiFactory.CreateWithOverrides(new Dictionary<string, string?>
        {
            ["Limits:MaxRequestBodyBytes"] = "512"
        });
        var client = Client(factory);

        var response = await client.PostAsync(
            "/v1/chat/completions",
            ChatBody(new string('x', 2_000)));

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("error").GetProperty("code").GetString()
            .Should().Be("request_too_large");
    }

    [Fact]
    public async Task Slow_provider_calls_hit_the_request_timeout()
    {
        using var factory = TokenGateApiFactory.CreateWithOverrides(new Dictionary<string, string?>
        {
            ["Limits:RequestTimeoutSeconds"] = "1"
        });
        var client = Client(factory);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = ChatBody("slow request")
        };
        request.Headers.TryAddWithoutValidation("x-tg-mock-delay-ms", "3000");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.GatewayTimeout);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("error").GetProperty("code").GetString()
            .Should().Be("request_timeout");
    }
}
