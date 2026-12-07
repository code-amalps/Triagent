using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TokenGate.Api.Tests.Fixtures;
using TokenGate.Core.Budgets;

namespace TokenGate.Api.Tests;

[Collection(OverheadCollection.Name)]
public sealed class BudgetTests
{
    [Fact]
    public async Task A_hard_limit_returns_429_budget_exceeded()
    {
        using var factory = CreateFactory();
        using var admin = CreateAdmin(factory);
        await CreateBudgetAsync(admin, new { monthlyUsd = 0.00000001m, hardLimit = true, softPercent = 80 });

        using var client = CreateTenant(factory);
        using var response = await SendChatAsync(client, "tg-cheap", Unique("hard"), app: null);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("error").GetProperty("code").GetString().Should().Be("budget_exceeded");
        body.GetProperty("error").GetProperty("type").GetString().Should().Be("rate_limit_error");
    }

    [Fact]
    public async Task Crossing_the_soft_threshold_fires_exactly_one_alert()
    {
        using var factory = CreateFactory();
        using var admin = CreateAdmin(factory);
        var budget = await CreateBudgetAsync(
            admin,
            new { monthlyUsd = 0.00005m, hardLimit = false, softPercent = 1 });
        var budgetId = budget.GetProperty("id").GetString();

        using var client = CreateTenant(factory);
        using var first = await SendChatAsync(client, "tg-cheap", Unique("soft-1"), app: null);
        first.StatusCode.Should().Be(HttpStatusCode.OK);

        using var second = await SendChatAsync(client, "tg-cheap", Unique("soft-2"), app: null);
        second.StatusCode.Should().Be(HttpStatusCode.OK);

        var alerts = await admin.GetFromJsonAsync<JsonElement>("/admin/v1/alerts");
        var rows = alerts.GetProperty("data");
        rows.GetArrayLength().Should().Be(1);
        rows[0].GetProperty("thresholdPercent").GetInt32().Should().Be(1);
        rows[0].GetProperty("budgetId").GetString().Should().Be(budgetId);
    }

    [Fact]
    public async Task Spend_is_reconciled_from_persisted_requests_after_a_restart()
    {
        using var factory = CreateFactory();
        using var admin = CreateAdmin(factory);
        using var client = CreateTenant(factory);
        var app = Unique("restart");
        var baseline = await GetWrittenAsync(admin);

        using var first = await SendChatAsync(client, "tg-cheap", "restart prompt one", app);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        await WaitForWrittenAsync(admin, baseline + 1);

        // Simulate a process restart: the in-memory counter and reconciliation cache are gone.
        factory.Services.GetRequiredService<InMemorySpendStore>().Clear();
        factory.Services.GetRequiredService<SpendInitializationCache>().Clear();

        await CreateBudgetAsync(admin, new { monthlyUsd = 0.00000001m, hardLimit = true, softPercent = 80 });

        using var second = await SendChatAsync(client, "tg-cheap", "restart prompt two", app);
        second.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Two_hundred_parallel_requests_do_not_overshoot_a_hard_limit()
    {
        using var factory = CreateFactory();
        using var admin = CreateAdmin(factory);
        const decimal limit = 0.00002m;
        await CreateBudgetAsync(admin, new { monthlyUsd = limit, hardLimit = true, softPercent = 80 });

        using var client = CreateTenant(factory);
        var app = Unique("concurrent");
        var requests = Enumerable.Range(0, 200)
            .Select(index => SendChatAsync(client, "tg-cheap", $"concurrent prompt {index}", app))
            .ToArray();

        var responses = await Task.WhenAll(requests);
        try
        {
            var succeeded = responses.Count(x => x.StatusCode == HttpStatusCode.OK);
            var denied = responses.Count(x => x.StatusCode == HttpStatusCode.TooManyRequests);

            succeeded.Should().BeGreaterThan(0);
            denied.Should().BeGreaterThan(0);
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }

        var budgets = await admin.GetFromJsonAsync<JsonElement>("/admin/v1/budgets");
        var spent = budgets.GetProperty("data")[0].GetProperty("spentUsd").GetDecimal();
        spent.Should().BeLessThanOrEqualTo(limit + 0.00001m);
    }

    private static TokenGateApiFactory CreateFactory() =>
        TokenGateApiFactory.CreateWithOverrides(new Dictionary<string, string?>
        {
            ["Budgets:Enabled"] = "true",
            ["Budgets:Store"] = "Memory",
            ["Budgets:DefaultSoftPercent"] = "80",
            ["Budgets:DefaultMaxOutputTokens"] = "8"
        });

    private static HttpClient CreateAdmin(TokenGateApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.AdminKey);
        return client;
    }

    private static HttpClient CreateTenant(TokenGateApiFactory factory)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);
        return client;
    }

    private static async Task<JsonElement> CreateBudgetAsync(HttpClient admin, object body)
    {
        using var response = await admin.PostAsJsonAsync("/admin/v1/budgets", body);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<HttpResponseMessage> SendChatAsync(
        HttpClient client,
        string model,
        string content,
        string? app)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model,
                messages = new[] { new { role = "user", content } }
            })
        };

        if (app is not null)
        {
            request.Headers.TryAddWithoutValidation("x-tg-app", app);
        }

        return await client.SendAsync(request);
    }

    private static async Task<long> GetWrittenAsync(HttpClient admin)
    {
        var stats = await admin.GetFromJsonAsync<JsonElement>("/admin/v1/metering/stats");
        return stats.GetProperty("written").GetInt64();
    }

    private static async Task WaitForWrittenAsync(HttpClient admin, long target)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await GetWrittenAsync(admin) >= target)
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new Xunit.Sdk.XunitException($"Timed out waiting for {target} written request records.");
    }

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}";
}
