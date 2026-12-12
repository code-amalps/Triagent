using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Api.Tests.Fixtures;

namespace TokenGate.Api.Tests;

/// <summary>
/// P8b compatibility coverage: tool calls, JSON mode, n&gt;1, vision content parts, stop,
/// logprobs and the embeddings endpoint. Every unsupported shape must fail with an
/// OpenAI-format error instead of being silently ignored.
/// </summary>
public sealed class CompatibilityTests : IClassFixture<TokenGateApiFactory>
{
    private readonly HttpClient _client;

    public CompatibilityTests(TokenGateApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Non_streaming_tool_call_returns_openai_tool_shape()
    {
        using var response = await SendChatAsync(new
        {
            model = "tg-cheap",
            temperature = 0,
            messages = new[] { new { role = "user", content = "Look up order 42" } },
            tools = new[]
            {
                new
                {
                    type = "function",
                    function = new
                    {
                        name = "lookup_order",
                        description = "Look up an order",
                        parameters = new { type = "object", properties = new { id = new { type = "string" } } }
                    }
                }
            }
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var choice = body.GetProperty("choices")[0];
        choice.GetProperty("finish_reason").GetString().Should().Be("tool_calls");

        var message = choice.GetProperty("message");
        if (message.TryGetProperty("content", out var content))
        {
            content.ValueKind.Should().Be(JsonValueKind.Null);
        }

        var toolCall = message.GetProperty("tool_calls")[0];
        toolCall.GetProperty("id").GetString().Should().StartWith("call_");
        toolCall.GetProperty("type").GetString().Should().Be("function");
        toolCall.GetProperty("function").GetProperty("name").GetString().Should().Be("lookup_order");
        toolCall.GetProperty("function").GetProperty("arguments").GetString().Should().Contain("query");
    }

    [Fact]
    public async Task Streaming_tool_call_emits_tool_calls_delta_and_finish_reason()
    {
        using var request = CreateRequest(new
        {
            model = "tg-cheap",
            temperature = 0,
            stream = true,
            messages = new[] { new { role = "user", content = "Look up order 42" } },
            tools = new[]
            {
                new
                {
                    type = "function",
                    function = new { name = "lookup_order", parameters = new { type = "object" } }
                }
            }
        });

        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var payloads = await ReadSsePayloadsAsync(response);

        var chunks = payloads
            .Where(payload => payload != "[DONE]")
            .Select(payload => JsonDocument.Parse(payload))
            .ToList();

        chunks.Any(chunk =>
            chunk.RootElement.GetProperty("choices")[0].GetProperty("delta")
                .TryGetProperty("tool_calls", out _)).Should().BeTrue();
        chunks.Any(chunk =>
        {
            var choice = chunk.RootElement.GetProperty("choices")[0];
            return choice.TryGetProperty("finish_reason", out var finish) &&
                   finish.GetString() == "tool_calls";
        }).Should().BeTrue();
    }

    [Fact]
    public async Task Required_tool_choice_returns_parallel_tool_calls()
    {
        using var response = await SendChatAsync(new
        {
            model = "tg-cheap",
            temperature = 0,
            messages = new[] { new { role = "user", content = "Run both checks" } },
            tools = new object[]
            {
                new { type = "function", function = new { name = "check_a", parameters = new { type = "object" } } },
                new { type = "function", function = new { name = "check_b", parameters = new { type = "object" } } }
            },
            tool_choice = "required"
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("choices")[0].GetProperty("message")
            .GetProperty("tool_calls").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Json_mode_returns_parseable_json()
    {
        using var response = await SendChatAsync(new
        {
            model = "tg-cheap",
            temperature = 0,
            messages = new[] { new { role = "user", content = "Return a JSON answer" } },
            response_format = new { type = "json_object" }
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var content = body.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
        using var parsed = JsonDocument.Parse(content!);
        parsed.RootElement.GetProperty("answer").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Multiple_choices_are_returned_uncached_and_the_limit_is_enforced()
    {
        using var response = await SendChatAsync(new
        {
            model = "tg-cheap",
            temperature = 0,
            n = 2,
            messages = new[] { new { role = "user", content = "Give me two options" } }
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("x-tg-cache").Single().Should().Be("BYPASS");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("choices").GetArrayLength().Should().Be(2);
        body.GetProperty("choices")[1].GetProperty("index").GetInt32().Should().Be(1);

        using var tooMany = await SendChatAsync(new
        {
            model = "tg-cheap",
            n = 9,
            messages = new[] { new { role = "user", content = "Too many" } }
        });

        tooMany.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await tooMany.Content.ReadFromJsonAsync<JsonElement>();
        error.GetProperty("error").GetProperty("param").GetString().Should().Be("n");
        error.GetProperty("error").GetProperty("code").GetString().Should().Be("invalid_parameter");
    }

    [Fact]
    public async Task Image_content_parts_are_passed_through_and_bypass_the_cache()
    {
        using var response = await SendChatAsync(new
        {
            model = "tg-cheap",
            temperature = 0,
            messages = new[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = "What is in this image?" },
                        new
                        {
                            type = "image_url",
                            image_url = new { url = "data:image/png;base64,iVBORw0KGgo=" }
                        }
                    }
                }
            }
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("x-tg-cache").Single().Should().Be("BYPASS");
    }

    [Fact]
    public async Task Stop_sequences_truncate_the_mock_answer()
    {
        using var response = await SendChatAsync(new
        {
            model = "tg-cheap",
            temperature = 0,
            stop = "STOP",
            messages = new[] { new { role = "user", content = "Say hello STOP and then keep talking" } }
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var content = body.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
        content.Should().NotBeNullOrWhiteSpace();
        content.Should().NotContain("STOP");
    }

    [Fact]
    public async Task Logprobs_are_returned_when_requested()
    {
        using var response = await SendChatAsync(new
        {
            model = "tg-cheap",
            temperature = 0,
            logprobs = true,
            top_logprobs = 2,
            messages = new[] { new { role = "user", content = "Show token log probabilities" } }
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var logprobs = body.GetProperty("choices")[0].GetProperty("logprobs");
        logprobs.GetProperty("content").GetArrayLength().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Embeddings_support_single_and_batched_inputs()
    {
        using var single = await SendAsync("/v1/embeddings", new { model = "text-embedding-3-small", input = "hello world" });
        single.StatusCode.Should().Be(HttpStatusCode.OK);
        var singleBody = await single.Content.ReadFromJsonAsync<JsonElement>();
        singleBody.GetProperty("object").GetString().Should().Be("list");
        singleBody.GetProperty("model").GetString().Should().Be("text-embedding-3-small");
        singleBody.GetProperty("data")[0].GetProperty("embedding").GetArrayLength().Should().Be(512);
        singleBody.GetProperty("usage").GetProperty("prompt_tokens").GetInt32().Should().BeGreaterThan(0);

        using var batch = await SendAsync(
            "/v1/embeddings",
            new { model = "text-embedding-3-small", input = new[] { "first", "second", "third" } });
        batch.StatusCode.Should().Be(HttpStatusCode.OK);
        var batchBody = await batch.Content.ReadFromJsonAsync<JsonElement>();
        batchBody.GetProperty("data").GetArrayLength().Should().Be(3);
        batchBody.GetProperty("data")[2].GetProperty("index").GetInt32().Should().Be(2);

        using var shaped = await SendAsync(
            "/v1/embeddings",
            new { model = "text-embedding-3-small", input = "hello", dimensions = 64 });
        shaped.StatusCode.Should().Be(HttpStatusCode.OK);
        var shapedBody = await shaped.Content.ReadFromJsonAsync<JsonElement>();
        shapedBody.GetProperty("data")[0].GetProperty("embedding").GetArrayLength().Should().Be(64);
    }

    [Fact]
    public async Task Embeddings_reject_token_arrays_with_an_openai_error()
    {
        using var response = await SendAsync(
            "/v1/embeddings",
            new { model = "text-embedding-3-small", input = new[] { 1, 2, 3 } });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("error").GetProperty("param").GetString().Should().Be("input");
        body.GetProperty("error").GetProperty("code").GetString().Should().Be("unsupported_parameter");
    }

    private async Task<HttpResponseMessage> SendChatAsync(object body)
    {
        using var request = CreateRequest(body);
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> SendAsync(string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);
        return await _client.SendAsync(request);
    }

    private static HttpRequestMessage CreateRequest(object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);
        return request;
    }

    private static async Task<List<string>> ReadSsePayloadsAsync(HttpResponseMessage response)
    {
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var payloads = new List<string>();
        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                payloads.Add(line[6..]);
            }
        }

        return payloads;
    }
}
