using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TokenGate.Api.Tests.Fixtures;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Persistence;
using TokenGate.Persistence.Entities;
using TokenGate.Providers.Mock;

namespace TokenGate.Api.Tests;

public sealed class CacheTests : IClassFixture<TokenGateApiFactory>
{
    private const string CacheHeader = "x-tg-cache";
    private const string CostHeader = "x-tg-cost-usd";
    private const string TokensSavedHeader = "x-tg-tokens-saved";

    private readonly TokenGateApiFactory _factory;
    private readonly HttpClient _client;
    private readonly MockProvider _mock;

    public CacheTests(TokenGateApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _mock = factory.Services.GetRequiredService<MockProvider>();
    }

    [Fact]
    public async Task Identical_request_returns_hit_exact_and_zero_cost_without_provider_call()
    {
        var prompt = Unique("exact");
        var callsBefore = _mock.CallCount;

        using var first = await SendChatAsync(_client, prompt, temperature: 0);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();

        using var second = await SendChatAsync(_client, prompt, temperature: 0);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        second.Headers.GetValues(CacheHeader).Single().Should().Be("HIT-EXACT");
        second.Headers.GetValues(CostHeader).Single().Should().Be("0.00000000");
        second.Headers.GetValues(TokensSavedHeader).Single().Should().NotBe("0");
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();

        _mock.CallCount.Should().Be(callsBefore + 1, "the cached answer must not reach the provider");

        var firstContent = firstBody.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
        var secondContent = secondBody.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
        secondContent.Should().Be(firstContent);
        secondBody.GetProperty("usage").GetProperty("total_tokens").GetInt32().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Bypass_header_skips_the_cache_but_does_not_remove_the_entry()
    {
        var prompt = Unique("bypass");
        var callsBefore = _mock.CallCount;

        using var first = await SendChatAsync(_client, prompt, temperature: 0);
        first.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");

        using var bypass = await SendChatAsync(_client, prompt, temperature: 0, cacheDirective: "bypass");
        bypass.StatusCode.Should().Be(HttpStatusCode.OK);
        bypass.Headers.GetValues(CacheHeader).Single().Should().Be("BYPASS");

        using var third = await SendChatAsync(_client, prompt, temperature: 0);
        third.Headers.GetValues(CacheHeader).Single().Should().Be("HIT-EXACT");

        _mock.CallCount.Should().Be(callsBefore + 2);
    }

    [Fact]
    public async Task Refresh_header_forces_a_provider_call_and_replaces_the_entry()
    {
        var prompt = Unique("refresh");
        var callsBefore = _mock.CallCount;

        using var first = await SendChatAsync(_client, prompt, temperature: 0);
        first.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");

        using var refresh = await SendChatAsync(_client, prompt, temperature: 0, cacheDirective: "refresh");
        refresh.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");

        using var third = await SendChatAsync(_client, prompt, temperature: 0);
        third.Headers.GetValues(CacheHeader).Single().Should().Be("HIT-EXACT");

        _mock.CallCount.Should().Be(callsBefore + 2);
    }

    [Fact]
    public async Task Streaming_cache_hit_replays_sse_without_calling_the_provider()
    {
        var prompt = Unique("stream");
        var callsBefore = _mock.CallCount;

        using var first = await SendStreamingAsync(prompt);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");
        var firstText = await ReadSseContentAsync(first);

        using var second = await SendStreamingAsync(prompt);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        second.Headers.GetValues(CacheHeader).Single().Should().Be("HIT-EXACT");
        second.Headers.GetValues(CostHeader).Single().Should().Be("0.00000000");
        var secondText = await ReadSseContentAsync(second);

        firstText.Should().NotBeNullOrWhiteSpace();
        secondText.Should().Be(firstText);
        _mock.CallCount.Should().Be(callsBefore + 1);
    }

    [Fact]
    public async Task Two_tenants_with_identical_prompts_never_share_entries()
    {
        var secondTenant = await CreateTenantKeyAsync();
        var prompt = Unique("tenant-isolation");
        var callsBefore = _mock.CallCount;

        using var first = await SendChatAsync(_client, prompt, 0, answer: "tenant-one");
        first.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");
        (await ReadContentAsync(first)).Should().Be("tenant-one");

        using var second = await SendChatAsync(_client, prompt, 0, key: secondTenant.Key, answer: "tenant-two");
        second.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");
        (await ReadContentAsync(second)).Should().Be("tenant-two");

        using var third = await SendChatAsync(_client, prompt, 0, answer: "ignored");
        third.Headers.GetValues(CacheHeader).Single().Should().Be("HIT-EXACT");
        (await ReadContentAsync(third)).Should().Be("tenant-one");

        using var fourth = await SendChatAsync(_client, prompt, 0, key: secondTenant.Key, answer: "ignored");
        fourth.Headers.GetValues(CacheHeader).Single().Should().Be("HIT-EXACT");
        (await ReadContentAsync(fourth)).Should().Be("tenant-two");

        _mock.CallCount.Should().Be(callsBefore + 2);
    }

    [Fact]
    public async Task Cache_stats_and_purge_endpoints_work_for_admins()
    {
        var prompt = Unique("stats");
        using var warmup = await SendChatAsync(_client, prompt, temperature: 0);
        warmup.StatusCode.Should().Be(HttpStatusCode.OK);

        using var statsResponse = await SendAdminAsync(HttpMethod.Get, "/admin/v1/cache/stats");
        statsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var stats = await statsResponse.Content.ReadFromJsonAsync<JsonElement>();
        stats.GetProperty("provider").GetString().Should().Be("Memory");
        stats.GetProperty("entries").GetInt64().Should().BeGreaterThan(0);
        stats.GetProperty("stores").GetInt64().Should().BeGreaterThan(0);

        using var purgeResponse = await SendAdminAsync(HttpMethod.Post, "/admin/v1/cache/purge");
        purgeResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var purge = await purgeResponse.Content.ReadFromJsonAsync<JsonElement>();
        purge.GetProperty("purged").GetInt64().Should().BeGreaterThan(0);

        using var afterPurge = await SendChatAsync(_client, prompt, temperature: 0);
        afterPurge.Headers.GetValues(CacheHeader).Single().Should().Be("MISS");
    }

    [Fact]
    public async Task Redis_outage_fails_open_and_keeps_serving()
    {
        using var factory = TokenGateApiFactory.CreateWithOverrides(new Dictionary<string, string?>
        {
            ["Cache:Provider"] = "Redis",
            ["Redis:Enabled"] = "true",
            ["Redis:ConnectionString"] = "127.0.0.1:6399,abortConnect=false,connectTimeout=200",
            ["Cache:OperationTimeoutMs"] = "200"
        });
        using var client = factory.CreateClient();
        var prompt = Unique("redis-down");

        using var first = await SendChatAsync(client, prompt, temperature: 0);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.GetValues(CacheHeader).Single().Should().BeOneOf("MISS", "BYPASS");

        using var second = await SendChatAsync(client, prompt, temperature: 0);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        second.Headers.GetValues(CacheHeader).Single().Should().BeOneOf("MISS", "BYPASS");
    }

    private async Task<(string Key, string TenantId)> CreateTenantKeyAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        var tenantId = "01JTEST" + Guid.NewGuid().ToString("N")[..19].ToUpperInvariant();
        var rawKey = ApiKeyHasher.CreateKey();

        db.Tenants.Add(new Tenant
        {
            Id = tenantId,
            Name = "Second tenant",
            CreatedAt = DateTimeOffset.UtcNow
        });
        db.ApiKeys.Add(new ApiKeyEntity
        {
            Id = Ulid.NewUlid(),
            TenantId = tenantId,
            KeyPrefix = ApiKeyHasher.Prefix(rawKey),
            KeyHash = ApiKeyHasher.Hash(rawKey),
            IsAdmin = false,
            AllowLogging = true,
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        return (rawKey, tenantId);
    }

    private static async Task<HttpResponseMessage> SendChatAsync(
        HttpClient client,
        string prompt,
        double temperature,
        string? cacheDirective = null,
        string? key = null,
        string? answer = null)
    {
        var body = new
        {
            model = "tg-cheap",
            temperature,
            messages = new[] { new { role = "user", content = prompt } }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            key ?? TokenGateApiFactory.TenantKey);

        if (cacheDirective is not null)
        {
            request.Headers.Add(CacheHeader, cacheDirective);
        }

        if (answer is not null)
        {
            request.Headers.Add("x-tg-mock-answer", answer);
        }

        return await client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> SendStreamingAsync(string prompt)
    {
        var body = new
        {
            model = "tg-cheap",
            temperature = 0,
            stream = true,
            stream_options = new { include_usage = true },
            messages = new[] { new { role = "user", content = prompt } }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);

        return await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    private async Task<HttpResponseMessage> SendAdminAsync(HttpMethod method, string path)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.AdminKey);
        return await _client.SendAsync(request);
    }

    private static async Task<string> ReadSseContentAsync(HttpResponseMessage response)
    {
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);
        var content = new StringBuilder();

        while (await reader.ReadLineAsync() is { } line)
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal))
            {
                continue;
            }

            var payload = line[6..];
            if (payload == "[DONE]")
            {
                continue;
            }

            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.TryGetProperty("choices", out var choices) &&
                choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("delta", out var delta) &&
                delta.TryGetProperty("content", out var text) &&
                text.ValueKind == JsonValueKind.String)
            {
                content.Append(text.GetString());
            }
        }

        return content.ToString();
    }

    private static async Task<string?> ReadContentAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
    }

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}
