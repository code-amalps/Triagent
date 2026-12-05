using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit.Abstractions;

namespace TokenGate.Api.Tests;

/// <summary>
/// Measures streaming time-to-first-byte in-process with zero simulated provider latency.
/// The result is gateway plus test-host overhead, not network time.
/// </summary>
public sealed class OverheadProbeTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private readonly ITestOutputHelper _output;

    public OverheadProbeTests(ITestOutputHelper output)
    {
        _output = output;
        _factory = new OverheadFactory();
        _client = _factory.CreateClient();
    }

    [Fact]
    public async Task Streaming_time_to_first_byte_overhead_stays_below_ten_ms()
    {
        for (var i = 0; i < 5; i++)
        {
            await MeasureOnceAsync(i);
        }

        var samples = new List<double>();
        for (var i = 0; i < 30; i++)
        {
            samples.Add(await MeasureOnceAsync(i));
        }

        var ordered = samples.OrderBy(x => x).ToList();
        var p50 = ordered[(int)Math.Ceiling(0.50 * ordered.Count) - 1];
        var p95 = ordered[(int)Math.Ceiling(0.95 * ordered.Count) - 1];

        _output.WriteLine("Streaming TTFB overhead samples (ms): {0}", string.Join(", ", samples.Select(s => s.ToString("F2"))));
        _output.WriteLine("p50={0:F2} ms, p95={1:F2} ms over {2} requests", p50, p95, samples.Count);

        p95.Should().BeLessThan(10);
    }

    private async Task<double> MeasureOnceAsync(int index)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                model = "tg-cheap",
                stream = true,
                messages = new[] { new { role = "user", content = $"ttfb probe {index}" } }
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "tg_live_dev_only_change_me");

        var watch = Stopwatch.StartNew();
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                break;
            }
        }

        watch.Stop();
        return watch.Elapsed.TotalMilliseconds;
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private sealed class OverheadFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Providers:Mock:DefaultLatencyMs"] = "0",
                    ["Providers:Mock:StreamChunkDelayMs"] = "0"
                });
            });
        }
    }
}
