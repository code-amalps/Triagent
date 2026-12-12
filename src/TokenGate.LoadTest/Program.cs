using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace TokenGate.LoadTest;

/// <summary>
/// A small closed-loop HTTP load generator for the gateway. It is deliberately dependency-free
/// so the recorded run can be reproduced with the SDK alone. The tool never asserts on numbers;
/// it writes JSON that <c>scripts/loadtest.ps1</c> turns into a markdown record.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var options = LoadOptions.Parse(args);
        if (options is null)
        {
            Console.Error.WriteLine(
                "usage: TokenGate.LoadTest --url http://127.0.0.1:5099 --key tg_... " +
                "[--model tg-cheap] [--duration 15] [--concurrency 24] [--output load.json]");
            return 2;
        }

        using var client = new HttpClient(new SocketsHttpHandler
        {
            MaxConnectionsPerServer = options.Concurrency * 2,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            BaseAddress = new Uri(options.Url, UriKind.Absolute),
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", options.Key);

        var prompts = BuildPrompts();
        var latencies = new List<double>[options.Concurrency];
        var statuses = new int[options.Concurrency, 6];
        var errors = new int[options.Concurrency];
        var completed = new long[options.Concurrency];
        using var stop = new CancellationTokenSource();

        Console.WriteLine(
            $"Warmup for {options.WarmupSeconds}s, then {options.DurationSeconds}s at concurrency {options.Concurrency}.");

        var warmup = Stopwatch.StartNew();
        while (warmup.Elapsed < TimeSpan.FromSeconds(options.WarmupSeconds))
        {
            await SendAsync(client, options.Model, prompts[0], CancellationToken.None);
            await Task.Delay(10);
        }

        var overall = Stopwatch.StartNew();
        var tasks = new Task[options.Concurrency];
        for (var worker = 0; worker < options.Concurrency; worker++)
        {
            var index = worker;
            latencies[index] = new List<double>(capacity: 1024);
            tasks[index] = Task.Run(async () =>
            {
                var random = new Random(7_000 + index);
                while (!stop.IsCancellationRequested)
                {
                    var prompt = prompts[random.Next(prompts.Count)];
                    var request = Stopwatch.StartNew();
                    try
                    {
                        using var response = await SendAsync(client, options.Model, prompt, CancellationToken.None);
                        request.Stop();
                        latencies[index].Add(request.Elapsed.TotalMilliseconds);
                        var bucket = response.StatusCode switch
                        {
                            HttpStatusCode.OK => 0,
                            HttpStatusCode.TooManyRequests => 1,
                            HttpStatusCode.BadRequest => 2,
                            HttpStatusCode.Unauthorized => 3,
                            HttpStatusCode.GatewayTimeout => 4,
                            _ => 5
                        };
                        statuses[index, bucket]++;
                    }
                    catch (Exception)
                    {
                        request.Stop();
                        errors[index]++;
                    }

                    completed[index]++;
                }
            });
        }

        await Task.Delay(TimeSpan.FromSeconds(options.DurationSeconds));
        stop.Cancel();
        await Task.WhenAll(tasks);
        overall.Stop();

        var allLatencies = latencies.SelectMany(batch => batch).OrderBy(value => value).ToArray();
        var total = completed.Sum();
        var elapsed = overall.Elapsed.TotalSeconds;
        var statusTotals = new int[6];
        for (var worker = 0; worker < options.Concurrency; worker++)
        {
            for (var bucket = 0; bucket < 6; bucket++)
            {
                statusTotals[bucket] += statuses[worker, bucket];
            }
        }

        var result = new LoadResult(
            options.Url,
            options.Model,
            options.Concurrency,
            Math.Round(elapsed, 3),
            total,
            Math.Round(total / elapsed, 2),
            errors.Sum(),
            new Dictionary<string, int>
            {
                ["ok"] = statusTotals[0],
                ["rate_limited"] = statusTotals[1],
                ["bad_request"] = statusTotals[2],
                ["unauthorized"] = statusTotals[3],
                ["timeout"] = statusTotals[4],
                ["other"] = statusTotals[5]
            },
            Percentiles(allLatencies),
            DateTimeOffset.UtcNow);

        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
        if (options.Output is not null)
        {
            File.WriteAllText(options.Output, json);
        }

        Console.WriteLine(json);
        return errors.Sum() == 0 && statusTotals[0] > 0 ? 0 : 1;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        string model,
        string prompt,
        CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new
        {
            model,
            messages = new[] { new { role = "user", content = prompt } },
            max_tokens = 64,
            temperature = 0
        });

        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        return await client.PostAsync("/v1/chat/completions", content, cancellationToken);
    }

    private static List<string> BuildPrompts()
    {
        // 70% of the prompts repeat, so the gateway exercises its exact cache under load while
        // 30% stay unique and exercise the full provider path.
        var prompts = new List<string>(600);
        for (var index = 0; index < 420; index++)
        {
            prompts.Add(SharedPrompt(index));
        }

        for (var index = 0; index < 180; index++)
        {
            prompts.Add($"Unique load-test request {index}: summarise ticket {Guid.NewGuid():N}.");
        }

        return prompts;
    }

    private static string SharedPrompt(int index) =>
        $"Load-test support question {index % 140}: how do I rotate a gateway key safely?";

    private static Dictionary<string, double> Percentiles(double[] sorted) => new()
    {
        ["mean"] = Math.Round(sorted.Average(), 3),
        ["p50"] = Math.Round(Percentile(sorted, 50), 3),
        ["p90"] = Math.Round(Percentile(sorted, 90), 3),
        ["p95"] = Math.Round(Percentile(sorted, 95), 3),
        ["p99"] = Math.Round(Percentile(sorted, 99), 3),
        ["max"] = Math.Round(sorted[^1], 3)
    };

    private static double Percentile(double[] sorted, double percentile)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        var rank = (percentile / 100d) * (sorted.Length - 1);
        var low = (int)Math.Floor(rank);
        var high = (int)Math.Ceiling(rank);
        return low == high ? sorted[low] : sorted[low] + ((sorted[high] - sorted[low]) * (rank - low));
    }
}

internal sealed record LoadResult(
    string Url,
    string Model,
    int Concurrency,
    double DurationSeconds,
    long Requests,
    double RequestsPerSecond,
    int Errors,
    Dictionary<string, int> StatusCodes,
    Dictionary<string, double> LatencyMs,
    DateTimeOffset RecordedAt);

internal sealed record LoadOptions(
    string Url,
    string Key,
    string Model,
    int DurationSeconds,
    int WarmupSeconds,
    int Concurrency,
    string? Output)
{
    public static LoadOptions? Parse(string[] args)
    {
        string? url = null;
        string? key = null;
        var model = "tg-cheap";
        var duration = 15;
        var warmup = 2;
        var concurrency = 24;
        string? output = null;

        for (var index = 0; index < args.Length; index++)
        {
            var next = index + 1 < args.Length ? args[index + 1] : null;
            switch (args[index])
            {
                case "--url" when next is not null:
                    url = next;
                    index++;
                    break;
                case "--key" when next is not null:
                    key = next;
                    index++;
                    break;
                case "--model" when next is not null:
                    model = next;
                    index++;
                    break;
                case "--duration" when next is not null && int.TryParse(next, out var parsedDuration):
                    duration = parsedDuration;
                    index++;
                    break;
                case "--warmup" when next is not null && int.TryParse(next, out var parsedWarmup):
                    warmup = parsedWarmup;
                    index++;
                    break;
                case "--concurrency" when next is not null && int.TryParse(next, out var parsedConcurrency):
                    concurrency = parsedConcurrency;
                    index++;
                    break;
                case "--output" when next is not null:
                    output = next;
                    index++;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(url) ||
            string.IsNullOrWhiteSpace(key) ||
            duration <= 0 ||
            warmup < 0 ||
            concurrency <= 0)
        {
            return null;
        }

        return new LoadOptions(
            url.TrimEnd('/'),
            key,
            model,
            duration,
            warmup,
            concurrency,
            output);
    }
}
