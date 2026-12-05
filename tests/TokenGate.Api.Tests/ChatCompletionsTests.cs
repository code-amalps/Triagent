using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TokenGate.Api.Tests;

public sealed class ChatCompletionsTests : IClassFixture<WebApplicationFactory<Program>>
{
    private const string DevKey = "tg_live_dev_only_change_me";
    private const string AdminKey = "tg_admin_dev_only_change_me";

    private readonly HttpClient _client;

    public ChatCompletionsTests(WebApplicationFactory<Program> factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Non_streaming_completion_returns_openai_shape_and_headers()
    {
        using var request = CreateRequest(new
        {
            model = "tg-cheap",
            messages = new[] { new { role = "user", content = "Hello TokenGate" } }
        });

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("x-tg-request-id").Should().ContainSingle();
        response.Headers.GetValues("x-tg-model-used").Single().Should().Be("mock-small");
        response.Headers.GetValues("x-tg-cache").Single().Should().Be("BYPASS");
        response.Headers.GetValues("x-tg-route-reason").Single().Should().Be("alias:tg-cheap");
        response.Headers.GetValues("x-tg-cost-usd").Single().Should().MatchRegex(@"^\d+\.\d{8}$");

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("id").GetString().Should().StartWith("chatcmpl-");
        body.GetProperty("object").GetString().Should().Be("chat.completion");
        body.GetProperty("model").GetString().Should().Be("mock-small");
        body.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()
            .Should().Contain("Mock answer");
        body.GetProperty("usage").GetProperty("total_tokens").GetInt32().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Streaming_completion_emits_sse_chunks_and_usage()
    {
        using var request = CreateRequest(new
        {
            model = "tg-cheap",
            stream = true,
            stream_options = new { include_usage = true },
            messages = new[] { new { role = "user", content = "Stream this answer please" } }
        });

        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);
        var payloads = new List<string>();

        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                payloads.Add(line[6..]);
            }
        }

        payloads.Should().NotBeEmpty();
        payloads[^1].Should().Be("[DONE]");

        var chunks = payloads
            .Where(p => p != "[DONE]")
            .Select(p => JsonDocument.Parse(p))
            .ToList();

        var hasFinish = chunks.Any(c =>
            c.RootElement.GetProperty("choices")[0].TryGetProperty("finish_reason", out var finish) &&
            finish.ValueKind == JsonValueKind.String &&
            finish.GetString() == "stop");
        hasFinish.Should().BeTrue("the stream should end with finish_reason stop");

        var hasContent = chunks.Any(c => c.RootElement.GetProperty("choices")[0]
            .GetProperty("delta").TryGetProperty("content", out _));
        hasContent.Should().BeTrue("at least one chunk should carry assistant content");

        var hasUsage = chunks.Any(c =>
        {
            if (!c.RootElement.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            return usage.GetProperty("total_tokens").GetInt32() > 0;
        });
        hasUsage.Should().BeTrue("the final chunk should include usage when requested");
    }

    [Fact]
    public async Task Invalid_key_returns_openai_authentication_error()
    {
        using var request = CreateRequest(new
        {
            model = "tg-cheap",
            messages = new[] { new { role = "user", content = "Hello" } }
        });
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "tg_live_wrong");

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("error").GetProperty("type").GetString().Should().Be("authentication_error");
        body.GetProperty("error").GetProperty("code").GetString().Should().Be("invalid_api_key");
    }

    [Fact]
    public async Task Missing_key_returns_401()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = new StringContent("""{"model":"tg-cheap","messages":[{"role":"user","content":"Hi"}]}""", Encoding.UTF8, "application/json")
        };

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Unknown_model_returns_model_not_found()
    {
        using var request = CreateRequest(new
        {
            model = "does-not-exist",
            messages = new[] { new { role = "user", content = "Hello" } }
        });

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("error").GetProperty("code").GetString().Should().Be("model_not_found");
    }

    [Fact]
    public async Task Auto_policy_routes_short_prompts_to_the_cheap_model()
    {
        using var request = CreateRequest(new
        {
            model = "tg-auto",
            messages = new[] { new { role = "user", content = "Short question" } }
        });

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("x-tg-model-used").Single().Should().Be("mock-small");
        response.Headers.GetValues("x-tg-route-reason").Single().Should().StartWith("policy:auto-v1:rule:");
    }

    [Fact]
    public async Task Tag_rule_routes_reasoning_to_premium()
    {
        using var request = CreateRequest(new
        {
            model = "tg-auto",
            messages = new[] { new { role = "user", content = "Think hard about this" } }
        });
        request.Headers.Add("x-tg-tags", "reasoning");

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("x-tg-model-used").Single().Should().Be("mock-large");
    }

    [Fact]
    public async Task Models_endpoint_lists_aliases_and_deployments()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/models");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DevKey);
        using var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("object").GetString().Should().Be("list");
        var ids = body.GetProperty("data").EnumerateArray().Select(x => x.GetProperty("id").GetString()).ToList();
        ids.Should().Contain(["tg-auto", "tg-cheap", "tg-premium", "mock-small", "mock-large"]);
    }

    [Fact]
    public async Task Provider_error_is_returned_in_openai_envelope()
    {
        using var request = CreateRequest(new
        {
            model = "tg-cheap",
            messages = new[] { new { role = "user", content = "Hello" } }
        });
        request.Headers.Add("x-tg-mock-status", "503");

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("error").GetProperty("type").GetString().Should().Be("server_error");
    }

    private static HttpRequestMessage CreateRequest(object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DevKey);
        return request;
    }
}
