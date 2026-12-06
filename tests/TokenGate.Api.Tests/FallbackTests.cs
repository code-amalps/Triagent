using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Api.Tests.Fixtures;

namespace TokenGate.Api.Tests;

public sealed class FallbackTests : IDisposable
{
    private const string FallbackModel = "tg-fallback";

    private readonly TokenGateApiFactory _factory;
    private readonly HttpClient _client;
    private readonly HttpClient _admin;

    public FallbackTests()
    {
        _factory = TokenGateApiFactory.CreateWithOverrides(new Dictionary<string, string?>
        {
            ["Routing:Aliases:tg-fallback:Chain:0"] = "mock-small",
            ["Routing:Aliases:tg-fallback:Chain:1"] = "mock-large",
            ["Routing:Aliases:tg-timeout:Chain:0"] = "mock-slow",
            ["Routing:Aliases:tg-timeout:Chain:1"] = "mock-large",
            ["Routing:Deployments:mock-slow:Provider"] = "mock",
            ["Routing:Deployments:mock-slow:Deployment"] = "mock-slow",
            ["Routing:Deployments:mock-slow:Model"] = "mock-slow",
            ["Routing:Deployments:mock-slow:TimeoutSeconds"] = "1"
        });

        _client = _factory.CreateClient();
        _admin = _factory.CreateClient();
        _admin.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.AdminKey);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(429)]
    public async Task A_transient_error_falls_back_to_the_next_deployment(int status)
    {
        using var request = ChatRequest(FallbackModel, "fallback please");
        request.Headers.TryAddWithoutValidation("x-tg-mock-status-mock-small", status.ToString());

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("x-tg-model-used").Single().Should().Be("mock-large");
        response.Headers.GetValues("x-tg-fallback-from").Single().Should().Be("mock-small");
        response.Headers.GetValues("x-tg-route-reason").Single().Should().Be("alias:tg-fallback");
    }

    [Fact]
    public async Task A_client_error_does_not_fall_back()
    {
        using var request = ChatRequest(FallbackModel, "bad request");
        request.Headers.TryAddWithoutValidation("x-tg-mock-status-mock-small", "400");

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_timeout_falls_back_to_the_next_deployment()
    {
        using var request = ChatRequest("tg-timeout", "slow answer");
        request.Headers.TryAddWithoutValidation("x-tg-mock-delay-ms-mock-slow", "3000");

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("x-tg-model-used").Single().Should().Be("mock-large");
        response.Headers.GetValues("x-tg-fallback-from").Single().Should().Be("mock-slow");
    }

    [Fact]
    public async Task A_streaming_error_falls_back_before_any_bytes_are_sent()
    {
        using var request = ChatRequest(FallbackModel, "stream fallback", stream: true);
        request.Headers.TryAddWithoutValidation("x-tg-mock-status-mock-small", "500");

        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("x-tg-model-used").Single().Should().Be("mock-large");
        response.Headers.GetValues("x-tg-fallback-from").Single().Should().Be("mock-small");

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);
        var payload = await reader.ReadToEndAsync();
        payload.Should().Contain("data: [DONE]");
    }

    [Fact]
    public async Task The_fallback_is_recorded_on_the_request()
    {
        var app = $"fallback-{Guid.NewGuid():N}";
        using var request = ChatRequest(FallbackModel, "record the fallback");
        request.Headers.TryAddWithoutValidation("x-tg-mock-status-mock-small", "500");
        request.Headers.TryAddWithoutValidation("x-tg-app", app);

        using var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var record = await WaitForRequestAsync(app);
        record.GetProperty("servedDeployment").GetString().Should().Be("mock-large");
        record.GetProperty("fallbackFrom").GetString().Should().Be("mock-small");
        record.GetProperty("routeReason").GetString().Should().Be("alias:tg-fallback");
    }

    private async Task<JsonElement> WaitForRequestAsync(string app)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var rows = await _admin.GetFromJsonAsync<JsonElement>(
                $"/admin/v1/requests?app={Uri.EscapeDataString(app)}&limit=10");
            if (rows.GetProperty("data").GetArrayLength() > 0)
            {
                return rows.GetProperty("data")[0].Clone();
            }

            await Task.Delay(50);
        }

        throw new Xunit.Sdk.XunitException($"Timed out waiting for a request record for app '{app}'.");
    }

    private static HttpRequestMessage ChatRequest(string model, string content, bool stream = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model,
                stream,
                messages = new[] { new { role = "user", content } }
            })
        };

        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);
        return request;
    }

    public void Dispose()
    {
        _client.Dispose();
        _admin.Dispose();
        _factory.Dispose();
    }
}
