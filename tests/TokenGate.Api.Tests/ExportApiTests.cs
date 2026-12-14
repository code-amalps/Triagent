using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Api.Tests.Fixtures;

namespace TokenGate.Api.Tests;

public sealed class ExportApiTests : IClassFixture<TokenGateApiFactory>
{
    private readonly TokenGateApiFactory _factory;

    public ExportApiTests(TokenGateApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Usage_exports_equal_dashboard_totals_and_requests_roll_up_to_the_same_numbers()
    {
        using var admin = CreateAdminClient();
        using var seed = await admin.PostAsync("/admin/v1/seed", null);
        seed.StatusCode.Should().Be(HttpStatusCode.OK);

        var app = $"export-{Guid.NewGuid():N}"[..24];
        using var tenant = CreateTenantClient(app);
        for (var i = 0; i < 3; i++)
        {
            using var response = await tenant.PostAsJsonAsync("/v1/chat/completions", new
            {
                model = "tg-cheap",
                messages = new[] { new { role = "user", content = $"Export row {i} contact user{i}@example.com" } }
            });
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var now = DateTimeOffset.UtcNow;
        var query = string.Join(
            '&',
            $"from={Uri.EscapeDataString(now.AddHours(-1).ToString("O"))}",
            $"to={Uri.EscapeDataString(now.AddMinutes(5).ToString("O"))}",
            $"app={Uri.EscapeDataString(app)}");

        var summary = await WaitForSummaryAsync(admin, query, expectedRequests: 3);

        using var usageJson = await admin.GetAsync($"/admin/v1/export/usage?{query}&format=json");
        usageJson.StatusCode.Should().Be(HttpStatusCode.OK);
        usageJson.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        var exportedSummary = await usageJson.Content.ReadFromJsonAsync<JsonElement>();

        exportedSummary.GetProperty("requests").GetInt64().Should().Be(summary.GetProperty("requests").GetInt64());
        exportedSummary.GetProperty("promptTokens").GetInt64()
            .Should().Be(summary.GetProperty("promptTokens").GetInt64());
        exportedSummary.GetProperty("completionTokens").GetInt64()
            .Should().Be(summary.GetProperty("completionTokens").GetInt64());
        exportedSummary.GetProperty("costUsd").GetDecimal()
            .Should().Be(summary.GetProperty("costUsd").GetDecimal());
        exportedSummary.GetProperty("cacheHits").GetInt64()
            .Should().Be(summary.GetProperty("cacheHits").GetInt64());

        using var usageCsvResponse = await admin.GetAsync($"/admin/v1/export/usage?{query}&format=csv");
        usageCsvResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        usageCsvResponse.Content.Headers.ContentType?.MediaType.Should().Be("text/csv");
        var usageCsv = await ReadCsvAsync(usageCsvResponse);
        var usageRow = usageCsv.Single();
        usageRow["requests"].Should().Be(summary.GetProperty("requests").GetInt64().ToString(CultureInfo.InvariantCulture));
        usageRow["promptTokens"].Should().Be(summary.GetProperty("promptTokens").GetInt64().ToString(CultureInfo.InvariantCulture));
        usageRow["completionTokens"].Should().Be(summary.GetProperty("completionTokens").GetInt64().ToString(CultureInfo.InvariantCulture));
        usageRow["costUsd"].Should().Be(summary.GetProperty("costUsd").GetDecimal().ToString(CultureInfo.InvariantCulture));

        var rows = await WaitForExportedRequestsAsync(admin, query, summary);
        rows.Should().HaveCount((int)summary.GetProperty("requests").GetInt64());
        rows.Should().OnlyContain(row => !row.GetProperty("internal").GetBoolean());
        foreach (var row in rows)
        {
            row.TryGetProperty("record", out _).Should().BeFalse();
            row.TryGetProperty("payload", out _).Should().BeFalse();
        }
        rows.Sum(row => row.GetProperty("promptTokens").GetInt64())
            .Should().Be(summary.GetProperty("promptTokens").GetInt64());
        rows.Sum(row => row.GetProperty("completionTokens").GetInt64())
            .Should().Be(summary.GetProperty("completionTokens").GetInt64());
        rows.Sum(row => row.GetProperty("costUsd").GetDecimal())
            .Should().Be(summary.GetProperty("costUsd").GetDecimal());

        // Exports carry only the redacted copy. Raw prompt text never leaves the database.
        var prompts = rows
            .Select(row => row.TryGetProperty("promptRedacted", out var value) ? value.GetString() : null)
            .Where(value => value is not null)
            .ToList();
        prompts.Should().NotBeEmpty();
        prompts.Should().OnlyContain(value => !value!.Contains("example.com", StringComparison.OrdinalIgnoreCase));
        prompts.Should().Contain(value => value!.Contains("[REDACTED:EMAIL]", StringComparison.Ordinal));

        using var requestsCsvResponse = await admin.GetAsync($"/admin/v1/export/requests?{query}&format=csv");
        requestsCsvResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var requestCsv = await ReadCsvAsync(requestsCsvResponse);
        requestCsv.Should().HaveCount(rows.Count);
        requestCsv.Sum(row => long.Parse(row["promptTokens"], CultureInfo.InvariantCulture))
            .Should().Be(summary.GetProperty("promptTokens").GetInt64());
        requestCsv.Sum(row => decimal.Parse(row["costUsd"], CultureInfo.InvariantCulture))
            .Should().Be(summary.GetProperty("costUsd").GetDecimal());
    }

    [Fact]
    public async Task Csv_export_neutralizes_spreadsheet_formulas_without_changing_json()
    {
        using var admin = CreateAdminClient();
        using var seed = await admin.PostAsync("/admin/v1/seed", null);
        seed.StatusCode.Should().Be(HttpStatusCode.OK);

        var app = $"formula-{Guid.NewGuid():N}"[..24];
        using var tenant = CreateTenantClient(app);
        using var message = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "tg-cheap",
                messages = new[] { new { role = "user", content = "Formula safe prompt" } }
            })
        };
        message.Headers.Add("x-tg-feature", "=1+1");
        using var chat = await tenant.SendAsync(message);
        chat.StatusCode.Should().Be(HttpStatusCode.OK);

        var now = DateTimeOffset.UtcNow;
        var query = string.Join(
            '&',
            $"from={Uri.EscapeDataString(now.AddHours(-1).ToString("O"))}",
            $"to={Uri.EscapeDataString(now.AddMinutes(5).ToString("O"))}",
            $"app={Uri.EscapeDataString(app)}");
        await WaitForSummaryAsync(admin, query, expectedRequests: 1);

        using var csvResponse = await admin.GetAsync($"/admin/v1/export/requests?{query}&format=csv");
        var csv = await ReadCsvAsync(csvResponse);
        csv.Single()["feature"].Should().Be("'=1+1");

        using var jsonResponse = await admin.GetAsync($"/admin/v1/export/requests?{query}&format=json");
        var json = await jsonResponse.Content.ReadFromJsonAsync<JsonElement>();
        json[0].GetProperty("feature").GetString().Should().Be("=1+1");
    }

    [Fact]
    public async Task Usage_time_series_export_matches_the_time_series_endpoint()
    {
        using var admin = CreateAdminClient();
        using var seed = await admin.PostAsync("/admin/v1/seed", null);
        seed.StatusCode.Should().Be(HttpStatusCode.OK);

        var app = $"series-{Guid.NewGuid():N}"[..24];
        using var tenant = CreateTenantClient(app);
        for (var i = 0; i < 2; i++)
        {
            using var response = await tenant.PostAsJsonAsync("/v1/chat/completions", new
            {
                model = "tg-cheap",
                messages = new[] { new { role = "user", content = $"Series row {i}" } }
            });
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var now = DateTimeOffset.UtcNow;
        var query = string.Join(
            '&',
            $"from={Uri.EscapeDataString(now.AddHours(-1).ToString("O"))}",
            $"to={Uri.EscapeDataString(now.AddMinutes(5).ToString("O"))}",
            $"app={Uri.EscapeDataString(app)}",
            "bucket=hour");

        await WaitForSummaryAsync(admin, query, expectedRequests: 2);

        var dashboard = await admin.GetFromJsonAsync<JsonElement>($"/admin/v1/usage/timeseries?{query}");
        var dashboardRequests = dashboard.EnumerateArray().Sum(point => point.GetProperty("requests").GetInt64());

        using var exportResponse = await admin.GetAsync($"/admin/v1/export/usage?{query}&view=timeseries&format=json");
        exportResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var exported = (await exportResponse.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        exported.Sum(point => point.GetProperty("requests").GetInt64()).Should().Be(dashboardRequests);
        exported.Sum(point => point.GetProperty("promptTokens").GetInt64())
            .Should().Be(dashboard.EnumerateArray().Sum(point => point.GetProperty("promptTokens").GetInt64()));
    }

    [Fact]
    public async Task Unsupported_format_is_rejected_and_viewer_keys_can_still_export()
    {
        using var admin = CreateAdminClient();
        using var bad = await admin.GetAsync("/admin/v1/export/usage?format=xml");
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var error = await bad.Content.ReadFromJsonAsync<JsonElement>();
        error.GetProperty("error").GetString().Should().Be("unsupported_format");

        // Viewer keys are read-only admin readers; every export endpoint is a GET.
        var viewerKey = await CreateViewerKeyAsync(admin);
        using var viewer = _factory.CreateClient();
        viewer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", viewerKey);
        using var csv = await viewer.GetAsync("/admin/v1/export/requests?format=csv");
        csv.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task OpenApi_document_is_published_and_the_reference_page_is_public()
    {
        using var client = _factory.CreateClient();
        using var document = await client.GetAsync("/openapi.json");
        document.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await document.Content.ReadFromJsonAsync<JsonElement>();
        json.GetProperty("openapi").GetString().Should().NotBeNullOrWhiteSpace();
        json.GetProperty("info").GetProperty("title").GetString().Should().Be("TokenGate API");
        var paths = json.GetProperty("paths");
        paths.TryGetProperty("/v1/chat/completions", out _).Should().BeTrue();
        paths.TryGetProperty("/admin/v1/requests", out _).Should().BeTrue();

        using var docs = await client.GetAsync("/docs");
        docs.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await docs.Content.ReadAsStringAsync();
        html.Should().Contain("TokenGate API");
    }

    private HttpClient CreateAdminClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.AdminKey);
        return client;
    }

    private async Task<string> CreateViewerKeyAsync(HttpClient admin)
    {
        using var response = await admin.PostAsJsonAsync("/admin/v1/keys", new
        {
            tenantId = TokenGateApiFactory.TenantId,
            defaultApp = "export-viewer",
            role = "viewer"
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        return created.GetProperty("key").GetString()!;
    }

    private HttpClient CreateTenantClient(string app)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", TokenGateApiFactory.TenantKey);
        client.DefaultRequestHeaders.Add("x-tg-app", app);
        return client;
    }

    private async Task<JsonElement> WaitForSummaryAsync(HttpClient admin, string query, int expectedRequests)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var summary = await admin.GetFromJsonAsync<JsonElement>($"/admin/v1/usage/summary?{query}");
            if (summary.GetProperty("requests").GetInt64() >= expectedRequests)
            {
                return summary;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Usage summary never reported {expectedRequests} requests.");
    }

    private async Task<List<JsonElement>> WaitForExportedRequestsAsync(
        HttpClient admin,
        string query,
        JsonElement summary)
    {
        // Request rows and their redacted payloads are written by separate background writers,
        // so the usage summary can be complete before every payload row has landed.
        var expected = (int)summary.GetProperty("requests").GetInt64();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await admin.GetAsync($"/admin/v1/export/requests?{query}&format=json");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var rows = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
            if (rows.Count == expected
                && rows.All(row => row.TryGetProperty("promptRedacted", out var prompt)
                    && !string.IsNullOrEmpty(prompt.GetString())))
            {
                return rows;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Request export never contained {expected} redacted prompt rows.");
    }

    private static async Task<List<Dictionary<string, string>>> ReadCsvAsync(HttpResponseMessage response)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync();
        bytes.Take(3).Should().Equal(Encoding.UTF8.GetPreamble(), "CSV exports start with a UTF-8 BOM");
        var text = Encoding.UTF8.GetString(bytes);
        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var headers = ParseCsvLine(lines[0]);
        return lines
            .Skip(1)
            .Select(line =>
            {
                var values = ParseCsvLine(line);
                values.Should().HaveCount(headers.Count);
                return headers.Zip(values, (key, value) => (key, value))
                    .ToDictionary(pair => pair.key, pair => pair.value, StringComparer.Ordinal);
            })
            .ToList();
    }

    private static List<string> ParseCsvLine(string line)
    {
        var values = new List<string>();
        var builder = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    builder.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    builder.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                values.Add(builder.ToString());
                builder.Clear();
            }
            else
            {
                builder.Append(c);
            }
        }

        values.Add(builder.ToString());
        return values;
    }
}
