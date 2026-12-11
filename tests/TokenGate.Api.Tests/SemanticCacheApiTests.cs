using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TokenGate.Api.Tests.Fixtures;
using TokenGate.Providers.Mock;

namespace TokenGate.Api.Tests;

/// <summary>
/// End-to-end coverage for P8: semantic lookup/store, scope isolation, the numeric guard,
/// trimming in the request pipeline and provider prompt-cache pricing.
/// </summary>
public sealed class SemanticCacheApiTests : IClassFixture<TokenGateApiFactory>
{
    private const string CacheHeader = "x-tg-cache";
    private const string CostHeader = "x-tg-cost-usd";
    private const string SimilarityHeader = "x-tg-similarity";

    private readonly TokenGateApiFactory _factory;
    private readonly HttpClient _client;
    private readonly MockProvider _mock;

    public SemanticCacheApiTests(TokenGateApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _mock = factory.Services.GetRequiredService<MockProvider>();
    }

    [Fact]
    public async Task A_paraphrase_is_served_as_a_semantic_hit_with_similarity_and_zero_cost()
    {
        var scope = Unique("semantic-scope");
        var callsBefore = _mock.CallCount;

        using var first = await SendAsync(_client, Body("How do I reset my password?", scope));
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");
        var firstContent = await ReadContentAsync(first);

        using var second = await SendAsync(_client, Body("Please change my passcode.", scope));
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        second.Headers.GetValues(CacheHeader).Single().Should().Be("HIT-SEMANTIC");
        second.Headers.GetValues(CostHeader).Single().Should().Be("0.00000000");
        second.Headers.GetValues("x-tg-tokens-saved").Single().Should().NotBe("0");

        var similarity = double.Parse(
            second.Headers.GetValues(SimilarityHeader).Single(),
            CultureInfo.InvariantCulture);
        similarity.Should().BeGreaterThanOrEqualTo(0.93);
        (await ReadContentAsync(second)).Should().Be(firstContent);
        _mock.CallCount.Should().Be(callsBefore + 1, "a semantic hit must not call the provider");
    }

    [Fact]
    public async Task A_different_system_prompt_or_route_never_matches()
    {
        var scope = Unique("scope-a");
        var otherScope = Unique("scope-b");
        var callsBefore = _mock.CallCount;

        using var first = await SendAsync(_client, Body("How do I reset my password?", scope));
        first.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");

        using var differentSystem = await SendAsync(_client, Body("Please change my passcode.", otherScope));
        differentSystem.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");

        using var differentRoute = await SendAsync(
            _client,
            Body("Please change my passcode.", scope, model: "tg-premium"));
        differentRoute.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");

        _mock.CallCount.Should().Be(callsBefore + 3);
    }

    [Fact]
    public async Task The_numeric_guard_rejects_a_high_similarity_prompt_with_a_different_number()
    {
        var scope = Unique("numeric");
        var callsBefore = _mock.CallCount;

        using var first = await SendAsync(_client, Body("Cancel order 100 immediately.", scope));
        first.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");

        using var second = await SendAsync(_client, Body("Cancel order 200 immediately.", scope));
        second.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");
        second.Headers.Contains(SimilarityHeader).Should().BeFalse();

        _mock.CallCount.Should().Be(callsBefore + 2);
    }

    [Fact]
    public async Task Requests_with_tools_bypass_the_semantic_cache()
    {
        var scope = Unique("tools");
        var callsBefore = _mock.CallCount;

        using var first = await SendAsync(_client, Body("How do I reset my password?", scope));
        first.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");

        using var withTools = await SendAsync(
            _client,
            Body("Please change my passcode.", scope, withTools: true));
        withTools.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");

        _mock.CallCount.Should().Be(callsBefore + 2);
    }

    [Fact]
    public async Task Admin_runtime_and_cache_stats_report_semantic_and_trimming_state()
    {
        var scope = Unique("stats");
        using var first = await SendAsync(_client, Body("How do I reset my password?", scope));
        using var second = await SendAsync(_client, Body("Please change my passcode.", scope));
        second.Headers.GetValues(CacheHeader).Single().Should().Be("HIT-SEMANTIC");

        using var runtime = await SendAdminAsync(HttpMethod.Get, "/admin/v1/runtime");
        runtime.StatusCode.Should().Be(HttpStatusCode.OK);
        var runtimeBody = await runtime.Content.ReadFromJsonAsync<JsonElement>();
        runtimeBody.GetProperty("cache").GetProperty("semanticEnabled").GetBoolean().Should().BeTrue();
        runtimeBody.GetProperty("cache").GetProperty("semanticIndex").GetString().Should().Be("Memory");
        runtimeBody.GetProperty("cache").GetProperty("semanticEmbedder").GetString().Should().Be("deterministic");
        runtimeBody.GetProperty("cache").GetProperty("semanticThreshold").GetDouble().Should().BeApproximately(0.93, 1e-6);
        runtimeBody.GetProperty("trimming").GetProperty("enabled").GetBoolean().Should().BeTrue();

        using var stats = await SendAdminAsync(HttpMethod.Get, "/admin/v1/cache/stats");
        stats.StatusCode.Should().Be(HttpStatusCode.OK);
        var statsBody = await stats.Content.ReadFromJsonAsync<JsonElement>();
        statsBody.GetProperty("semantic").GetProperty("hits").GetInt64().Should().BeGreaterThanOrEqualTo(1);
        statsBody.GetProperty("semantic").GetProperty("averageSimilarity").ValueKind
            .Should().NotBe(JsonValueKind.Null);
        statsBody.GetProperty("trimming").GetProperty("calls").GetInt64().Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Cached_prompt_tokens_are_priced_at_the_cached_rate()
    {
        using var factory = TokenGateApiFactory.CreateWithOverrides(new Dictionary<string, string?>
        {
            ["Cache:Enabled"] = "false",
            ["Providers:Mock:DefaultLatencyMs"] = "0",
            ["Providers:Mock:CachedPromptTokens"] = "10",
            ["Routing:Deployments:mock-small:Price:CachedInPer1M"] = "0.05"
        });
        using var client = factory.CreateClient();

        var prompt = string.Join(' ', Enumerable.Repeat("billing profile context", 12));
        using var response = await SendAsync(client, Body(prompt, system: null));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues(CacheHeader).Single().Should().Be("BYPASS");

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var usage = body.GetProperty("usage");
        var promptTokens = usage.GetProperty("prompt_tokens").GetInt32();
        var completionTokens = usage.GetProperty("completion_tokens").GetInt32();
        var cachedTokens = usage.GetProperty("prompt_tokens_details").GetProperty("cached_tokens").GetInt32();
        cachedTokens.Should().Be(10);

        var expected = decimal.Round(
            ((promptTokens - cachedTokens) * 0.15m + cachedTokens * 0.05m + completionTokens * 0.60m) / 1_000_000m,
            8,
            MidpointRounding.AwayFromZero);

        var actual = decimal.Parse(
            response.Headers.GetValues(CostHeader).Single(),
            CultureInfo.InvariantCulture);
        actual.Should().Be(expected);
    }

    [Fact]
    public async Task Dedupe_trimming_removes_repeated_context_before_the_provider_call()
    {
        using var factory = TokenGateApiFactory.CreateWithOverrides(new Dictionary<string, string?>
        {
            ["Cache:Enabled"] = "false",
            ["Trimming:Enabled"] = "true",
            ["Trimming:HistoryWindowEnabled"] = "false",
            ["Trimming:DedupeContextEnabled"] = "true",
            ["Trimming:StabilizeSystemPromptEnabled"] = "false",
            ["Trimming:MaxTokensCapEnabled"] = "false",
            ["Providers:Mock:DefaultLatencyMs"] = "0"
        });
        using var client = factory.CreateClient();

        object context = new { role = "user", content = "Account context: premium plan, eu-west region." };
        object question = new { role = "user", content = "What is my monthly price?" };

        using var duplicated = await SendAsync(client, new
        {
            model = "tg-cheap",
            temperature = 0,
            messages = new[] { context, context, question }
        });
        using var single = await SendAsync(client, new
        {
            model = "tg-cheap",
            temperature = 0,
            messages = new[] { context, question }
        });

        duplicated.StatusCode.Should().Be(HttpStatusCode.OK);
        single.StatusCode.Should().Be(HttpStatusCode.OK);

        var duplicatedPrompt = (await duplicated.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("usage").GetProperty("prompt_tokens").GetInt32();
        var singlePrompt = (await single.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("usage").GetProperty("prompt_tokens").GetInt32();

        duplicatedPrompt.Should().Be(singlePrompt);
    }

    private static object Body(
        string prompt,
        string? system,
        string model = "tg-cheap",
        bool withTools = false)
    {
        var messages = new List<object>();
        if (system is not null)
        {
            messages.Add(new { role = "system", content = system });
        }

        messages.Add(new { role = "user", content = prompt });

        return withTools
            ? new
            {
                model,
                temperature = 0,
                messages,
                tools = new[] { new { type = "function", name = "lookup" } }
            }
            : new { model, temperature = 0, messages };
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TokenGateApiFactory.TenantKey);
        return await client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> SendAdminAsync(HttpMethod method, string path)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TokenGateApiFactory.AdminKey);
        return await _client.SendAsync(request);
    }

    private static async Task<string?> ReadContentAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>())
        .GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}
