using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TokenGate.Api.Tests.Fixtures;
using TokenGate.Core.Metering;
using TokenGate.Core.Models;
using TokenGate.Core.Pricing;
using TokenGate.Persistence;

namespace TokenGate.Api.Tests;

public sealed class MeteringTests : IClassFixture<TokenGateApiFactory>
{
    private readonly TokenGateApiFactory _factory;
    private readonly HttpClient _client;

    public MeteringTests(TokenGateApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Non_streaming_request_is_persisted_with_usage_and_cost()
    {
        await SeedAsync();
        var app = UniqueApp("nonstream");
        var baseline = await GetWrittenAsync();

        using var response = await SendChatAsync(_client, "tg-cheap", "Metering test", app);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var usage = body.GetProperty("usage");

        await WaitForWrittenAsync(baseline + 1);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        var record = await db.Requests.AsNoTracking().SingleAsync(x => x.App == app);

        record.Streamed.Should().BeFalse();
        record.TokensEstimated.Should().BeFalse();
        record.PromptTokens.Should().Be(usage.GetProperty("prompt_tokens").GetInt32());
        record.CompletionTokens.Should().Be(usage.GetProperty("completion_tokens").GetInt32());
        record.StatusCode.Should().Be(200);
        record.ServedDeployment.Should().Be("mock-small");
        record.TenantId.Should().Be(TokenGateApiFactory.TenantId);

        var expected = PricingMath.CalculateCost(
            new PriceQuote(0.15m, 0.60m, null, DateTimeOffset.UtcNow),
            new Usage
            {
                PromptTokens = record.PromptTokens,
                CompletionTokens = record.CompletionTokens
            });
        record.CostUsd.Should().Be(expected);
    }

    [Fact]
    public async Task Streaming_request_meters_usage_without_leaking_it_to_the_client()
    {
        await SeedAsync();
        var app = UniqueApp("stream");
        var baseline = await GetWrittenAsync();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "tg-cheap",
                stream = true,
                messages = new[] { new { role = "user", content = "Stream metering" } }
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);
        request.Headers.Add("x-tg-app", app);

        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);
        var sawUsage = false;
        while (await reader.ReadLineAsync() is { } line)
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal) || line == "data: [DONE]")
            {
                continue;
            }

            using var chunk = JsonDocument.Parse(line[6..]);
            if (chunk.RootElement.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                sawUsage = true;
            }
        }

        sawUsage.Should().BeFalse("the client did not ask for stream usage");

        await WaitForWrittenAsync(baseline + 1);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        var record = await db.Requests.AsNoTracking().SingleAsync(x => x.App == app);

        record.Streamed.Should().BeTrue();
        record.TokensEstimated.Should().BeFalse();
        record.PromptTokens.Should().BeGreaterThan(0);
        record.CompletionTokens.Should().BeGreaterThan(0);
        record.TtfbMs.Should().NotBeNull();
    }

    [Fact]
    public async Task One_thousand_mock_requests_produce_one_thousand_rows_with_correct_cost_math()
    {
        await SeedAsync();
        var app = UniqueApp("bulk");
        var baseline = await GetWrittenAsync();

        await Parallel.ForEachAsync(
            Enumerable.Range(0, 1_000),
            new ParallelOptions { MaxDegreeOfParallelism = 20 },
            async (index, _) =>
            {
                using var response = await SendChatAsync(_client, "tg-cheap", $"Bulk metering request {index}", app);
                response.StatusCode.Should().Be(HttpStatusCode.OK);
            });

        await WaitForWrittenAsync(baseline + 1_000);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        var rows = await db.Requests.AsNoTracking().Where(x => x.App == app).ToListAsync();

        rows.Should().HaveCount(1_000);
        var price = new PriceQuote(0.15m, 0.60m, null, DateTimeOffset.UtcNow);
        foreach (var row in rows)
        {
            row.PromptTokens.Should().BeGreaterThan(0);
            row.CompletionTokens.Should().BeGreaterThan(0);
            row.TokensEstimated.Should().BeFalse();
            var expected = PricingMath.CalculateCost(price, new Usage
            {
                PromptTokens = row.PromptTokens,
                CompletionTokens = row.CompletionTokens
            });
            row.CostUsd.Should().Be(expected);
        }
    }

    [Fact]
    public async Task Admin_summary_matches_a_direct_sql_aggregate()
    {
        await SeedAsync();
        var app = UniqueApp("summary");
        var baseline = await GetWrittenAsync();
        for (var i = 0; i < 5; i++)
        {
            using var response = await SendChatAsync(_client, "tg-cheap", $"Summary request {i}", app);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        await WaitForWrittenAsync(baseline + 5);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
        var direct = await db.Requests.AsNoTracking().Where(x => x.App == app).ToListAsync();

        using var admin = CreateAdminClient();
        var from = DateTimeOffset.UtcNow.AddMinutes(-10).ToString("O", CultureInfo.InvariantCulture);
        var to = DateTimeOffset.UtcNow.AddMinutes(10).ToString("O", CultureInfo.InvariantCulture);
        var summary = await admin.GetFromJsonAsync<JsonElement>(
            $"/admin/v1/usage/summary?app={app}&from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}");

        summary.GetProperty("requests").GetInt64().Should().Be(direct.Count);
        summary.GetProperty("promptTokens").GetInt64().Should().Be(direct.Sum(x => (long)x.PromptTokens));
        summary.GetProperty("completionTokens").GetInt64().Should().Be(direct.Sum(x => (long)x.CompletionTokens));
        summary.GetProperty("costUsd").GetDecimal().Should().Be(direct.Sum(x => x.CostUsd));
    }

    [Fact]
    public async Task Effective_dated_pricing_uses_the_latest_price_already_in_effect()
    {
        using var factory = new TokenGateApiFactory();
        using var client = factory.CreateClient();
        using var admin = CreateAdminClient(factory);

        await CreatePriceAsync(admin, "mock-small", 1.0m, 2.0m, new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await CreatePriceAsync(admin, "mock-small", 9.0m, 9.0m, new DateTimeOffset(2999, 1, 1, 0, 0, 0, TimeSpan.Zero));

        var first = await SendAndReadUsageAndCostAsync(client, "Effective pricing A");
        var expectedFirst = PricingMath.CalculateCost(
            new PriceQuote(1.0m, 2.0m, null, DateTimeOffset.MinValue),
            new Usage { PromptTokens = first.Prompt, CompletionTokens = first.Completion });
        first.Cost.Should().Be(expectedFirst);

        await CreatePriceAsync(
            admin,
            "mock-small",
            3.0m,
            4.0m,
            DateTimeOffset.UtcNow.AddHours(-1));

        var second = await SendAndReadUsageAndCostAsync(client, "Effective pricing B");
        var expectedSecond = PricingMath.CalculateCost(
            new PriceQuote(3.0m, 4.0m, null, DateTimeOffset.MinValue),
            new Usage { PromptTokens = second.Prompt, CompletionTokens = second.Completion });
        second.Cost.Should().Be(expectedSecond);
    }

    [Fact]
    public async Task Keys_can_be_created_used_and_revoked()
    {
        await SeedAsync();
        using var admin = CreateAdminClient();

        using var created = await admin.PostAsJsonAsync("/admin/v1/keys", new
        {
            tenantId = TokenGateApiFactory.TenantId,
            defaultApp = "demo",
            isAdmin = false
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var key = body.GetProperty("key").GetString()!;
        var id = body.GetProperty("id").GetString()!;

        using var modelsRequest = new HttpRequestMessage(HttpMethod.Get, "/v1/models");
        modelsRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var models = await _client.SendAsync(modelsRequest);
        models.StatusCode.Should().Be(HttpStatusCode.OK);

        using var deleted = await admin.DeleteAsync($"/admin/v1/keys/{id}");
        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var revokedRequest = new HttpRequestMessage(HttpMethod.Get, "/v1/models");
        revokedRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var revoked = await _client.SendAsync(revokedRequest);
        revoked.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Seed_creates_demo_tenant_keys_and_prices()
    {
        using var factory = new TokenGateApiFactory();
        using var admin = CreateAdminClient(factory);

        using var seeded = await admin.PostAsync("/admin/v1/seed", null);
        seeded.StatusCode.Should().Be(HttpStatusCode.OK);

        var keys = await admin.GetFromJsonAsync<JsonElement>("/admin/v1/keys");
        keys.GetProperty("data").GetArrayLength().Should().BeGreaterThanOrEqualTo(2);

        var prices = await admin.GetFromJsonAsync<JsonElement>("/admin/v1/pricing");
        var deployments = prices.GetProperty("data").EnumerateArray()
            .Select(x => x.GetProperty("deployment").GetString())
            .ToList();
        deployments.Should().Contain(["mock-small", "mock-large"]);
    }

    [Fact]
    public async Task Database_outage_keeps_requests_succeeding_and_increments_drop_counter()
    {
        using var factory = TokenGateApiFactory.CreateWithCorruptDatabase();
        using var client = factory.CreateClient();
        using var admin = CreateAdminClient(factory);

        for (var i = 0; i < 5; i++)
        {
            using var response = await SendChatAsync(client, "tg-cheap", $"Outage request {i}");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var stats = await WaitForFailureAsync(admin);
        (stats.Failed + stats.Dropped).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Admin_usage_endpoints_return_timeseries_breakdown_and_cursor_pages()
    {
        await SeedAsync();
        var app = UniqueApp("explorer");
        var baseline = await GetWrittenAsync();
        for (var i = 0; i < 3; i++)
        {
            using var response = await SendChatAsync(_client, "tg-cheap", $"Explorer request {i}", app);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        await WaitForWrittenAsync(baseline + 3);

        using var admin = CreateAdminClient();
        var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(-10).ToString("O", CultureInfo.InvariantCulture));
        var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(10).ToString("O", CultureInfo.InvariantCulture));

        var series = await admin.GetFromJsonAsync<JsonElement>(
            $"/admin/v1/usage/timeseries?app={app}&bucket=hour&from={from}&to={to}");
        series.GetArrayLength().Should().BeGreaterThan(0);

        var breakdown = await admin.GetFromJsonAsync<JsonElement>(
            $"/admin/v1/usage/breakdown?by=app&app={app}&from={from}&to={to}");
        breakdown.EnumerateArray().Should().Contain(x => x.GetProperty("key").GetString() == app);

        var firstPage = await admin.GetFromJsonAsync<JsonElement>(
            $"/admin/v1/requests?app={app}&limit=2&from={from}&to={to}");
        firstPage.GetProperty("data").GetArrayLength().Should().Be(2);
        var cursor = firstPage.GetProperty("nextCursor").GetString();
        cursor.Should().NotBeNullOrWhiteSpace();

        var secondPage = await admin.GetFromJsonAsync<JsonElement>(
            $"/admin/v1/requests?app={app}&limit=2&cursor={cursor}&from={from}&to={to}");
        secondPage.GetProperty("data").GetArrayLength().Should().Be(1);
        var hasNext = secondPage.TryGetProperty("nextCursor", out var nextCursor);
        (hasNext ? nextCursor.ValueKind : JsonValueKind.Null).Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Tenant_key_cannot_call_admin_endpoints()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/admin/v1/usage/summary");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);
        using var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private async Task SeedAsync()
    {
        using var admin = CreateAdminClient();
        using var response = await admin.PostAsync("/admin/v1/seed", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static HttpClient CreateAdminClient(TokenGateApiFactory? factory = null)
    {
        var client = factory is null
            ? throw new InvalidOperationException("Use the instance helper for the shared factory.")
            : factory.CreateClient();

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.AdminKey);
        return client;
    }

    private HttpClient CreateAdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.AdminKey);
        return client;
    }

    private static async Task<HttpResponseMessage> SendChatAsync(
        HttpClient client,
        string model,
        string content,
        string? app = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model,
                messages = new[] { new { role = "user", content } }
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);
        if (app is not null)
        {
            request.Headers.Add("x-tg-app", app);
        }

        return await client.SendAsync(request);
    }

    private static async Task<(int Prompt, int Completion, decimal Cost)> SendAndReadUsageAndCostAsync(
        HttpClient client,
        string content)
    {
        using var response = await SendChatAsync(client, "tg-cheap", content);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var usage = body.GetProperty("usage");
        var cost = decimal.Parse(
            response.Headers.GetValues("x-tg-cost-usd").Single(),
            CultureInfo.InvariantCulture);

        return (
            usage.GetProperty("prompt_tokens").GetInt32(),
            usage.GetProperty("completion_tokens").GetInt32(),
            cost);
    }

    private static async Task CreatePriceAsync(
        HttpClient admin,
        string deployment,
        decimal inPer1M,
        decimal outPer1M,
        DateTimeOffset effectiveFrom)
    {
        using var response = await admin.PostAsJsonAsync("/admin/v1/pricing", new
        {
            deployment,
            inPer1MUsd = inPer1M,
            outPer1MUsd = outPer1M,
            effectiveFrom
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    private async Task<long> GetWrittenAsync()
    {
        using var admin = CreateAdminClient();
        var stats = await admin.GetFromJsonAsync<JsonElement>("/admin/v1/metering/stats");
        return stats.GetProperty("written").GetInt64();
    }

    private async Task WaitForWrittenAsync(long target)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await GetWrittenAsync() >= target)
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new Xunit.Sdk.XunitException($"Timed out waiting for {target} written request records.");
    }

    private static async Task<MeteringStats> WaitForFailureAsync(HttpClient admin)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var stats = await admin.GetFromJsonAsync<MeteringStats>("/admin/v1/metering/stats");
            if (stats is not null && stats.Failed + stats.Dropped > 0)
            {
                return stats;
            }

            await Task.Delay(50);
        }

        throw new Xunit.Sdk.XunitException("Timed out waiting for the metering writer to report a failure.");
    }

    private static string UniqueApp(string prefix) =>
        $"{prefix}-{Guid.NewGuid():N}";
}
