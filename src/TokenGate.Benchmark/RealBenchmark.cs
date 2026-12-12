using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TokenGate.Core.Models;
using TokenGate.Core.Tokens;

namespace TokenGate.Benchmark;

/// <summary>
/// A hard, pre-flight spend cap. A request is only sent when its worst-case estimated cost still
/// fits under the limit, so the cap cannot be exceeded even when a response uses more tokens than
/// expected. Actual cost is charged afterwards; the difference is refunded if the estimate was
/// conservative.
/// </summary>
public sealed class SpendCap
{
    public SpendCap(decimal limit)
    {
        if (limit <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The spend cap must be positive.");
        }

        Limit = limit;
    }

    public decimal Limit { get; }

    public decimal Spent { get; private set; }

    public bool IsExhausted => Spent >= Limit;

    public decimal Remaining => Math.Max(0m, Limit - Spent);

    public bool CanAfford(decimal worstCaseCost) => Spent + Math.Max(0m, worstCaseCost) <= Limit;

    /// <summary>Charges actual cost. Returns false when the cap was already reached.</summary>
    public bool Charge(decimal actualCost)
    {
        if (Spent >= Limit)
        {
            return false;
        }

        Spent = Math.Min(Limit, Spent + Math.Max(0m, actualCost));
        return true;
    }
}

/// <summary>One real run row, written as CSV when real credentials are available.</summary>
public sealed record RealRunRow(
    string Workload,
    string Condition,
    int Index,
    string Model,
    string Status,
    int PromptTokens,
    int CompletionTokens,
    decimal CostUsd,
    decimal SpentUsd);

/// <summary>
/// A capped real-model probe against a running gateway. It is a small, honest smoke run rather
/// than a full benchmark: the gateway's own condition configuration is deployment state, so the
/// probe varies only the model alias and the cache directive. It writes raw rows so the spend
/// and usage can be audited.
/// </summary>
public static class RealBenchmark
{
    public sealed record Options(
        string BaseUrl,
        string ApiKey,
        string PremiumModel,
        string AutoModel,
        decimal MaxCost,
        int PerWorkload,
        int MaxOutputTokens = 128);

    public static async Task<int> RunAsync(
        string root,
        Options options,
        HttpClient? httpClient = null,
        TextWriter? console = null)
    {
        console ??= Console.Out;
        var appSettingsPath = Path.Combine(root, "src", "TokenGate.Api", "appsettings.json");
        var prices = LoadPrices(appSettingsPath, options.PremiumModel, options.AutoModel);
        var outputDirectory = Path.Combine(root, "docs", "benchmark");
        Directory.CreateDirectory(outputDirectory);

        var cap = new SpendCap(options.MaxCost);
        var rows = new List<RealRunRow>();
        var client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", options.ApiKey);

        foreach (var workload in WorkloadGenerator.AllWorkloads)
        {
            var requests = WorkloadGenerator.Generate(2026, workload);
            foreach (var (condition, model, cacheDirective) in new[]
                     {
                         ("C0", options.PremiumModel, "bypass"),
                         ("C5", options.AutoModel, null)
                     })
            {
                foreach (var bench in requests.Take(Math.Max(1, options.PerWorkload)))
                {
                    var price = prices(model);
                    var request = bench.Request;
                    request.Model = model;
                    request.MaxTokens = options.MaxOutputTokens;

                    var promptEstimate = TokenEstimator.EstimatePrompt(request);
                    var worstCase = (promptEstimate + options.MaxOutputTokens) / 1_000_000m * price.OutPer1M;
                    if (!cap.CanAfford(worstCase))
                    {
                        rows.Add(new RealRunRow(workload, condition, bench.Index, model, "cap-reached", 0, 0, 0m, cap.Spent));
                        console.WriteLine($"Spend cap {cap.Limit:0.00} USD reached after {cap.Spent:0.0000} USD.");
                        WriteCsv(Path.Combine(outputDirectory, "real-run.csv"), rows);
                        return 0;
                    }

                    var body = JsonSerializer.Serialize(request, JsonDefaults.Api);
                    using var content = new StringContent(body, Encoding.UTF8, "application/json");
                    using var message = new HttpRequestMessage(HttpMethod.Post, options.BaseUrl.TrimEnd('/') + "/chat/completions")
                    {
                        Content = content
                    };
                    if (cacheDirective is not null)
                    {
                        message.Headers.TryAddWithoutValidation("x-tg-cache", cacheDirective);
                    }

                    try
                    {
                        using var response = await client.SendAsync(message).ConfigureAwait(false);
                        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                        {
                            rows.Add(new RealRunRow(workload, condition, bench.Index, model,
                                $"http-{(int)response.StatusCode}", 0, 0, 0m, cap.Spent));
                            console.WriteLine($"HTTP {(int)response.StatusCode}: {text[..Math.Min(200, text.Length)]}");
                            continue;
                        }

                        using var document = JsonDocument.Parse(text);
                        var usage = document.RootElement.TryGetProperty("usage", out var usageElement)
                            ? usageElement
                            : default;
                        var promptTokens = usage.ValueKind == JsonValueKind.Object &&
                                           usage.TryGetProperty("prompt_tokens", out var promptElement)
                            ? promptElement.GetInt32()
                            : 0;
                        var completionTokens = usage.ValueKind == JsonValueKind.Object &&
                                               usage.TryGetProperty("completion_tokens", out var completionElement)
                            ? completionElement.GetInt32()
                            : 0;
                        var cost = ((promptTokens / 1_000_000m) * price.InPer1M) +
                                   ((completionTokens / 1_000_000m) * price.OutPer1M);
                        cap.Charge(cost);
                        rows.Add(new RealRunRow(workload, condition, bench.Index, model, "ok",
                            promptTokens, completionTokens, cost, cap.Spent));
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                    {
                        rows.Add(new RealRunRow(workload, condition, bench.Index, model, "transport-error", 0, 0, 0m, cap.Spent));
                        console.WriteLine($"Request failed: {ex.Message}");
                    }
                }
            }
        }

        WriteCsv(Path.Combine(outputDirectory, "real-run.csv"), rows);
        console.WriteLine($"Wrote {rows.Count} rows, spent {cap.Spent:0.0000} of {cap.Limit:0.00} USD.");
        return 0;
    }

    private static void WriteCsv(string path, IReadOnlyList<RealRunRow> rows)
    {
        var builder = new StringBuilder();
        builder.AppendLine("workload,condition,index,model,status,promptTokens,completionTokens,costUsd,spentUsd");
        foreach (var row in rows)
        {
            builder.Append(row.Workload).Append(',')
                .Append(row.Condition).Append(',')
                .Append(row.Index).Append(',')
                .Append(row.Model).Append(',')
                .Append(row.Status).Append(',')
                .Append(row.PromptTokens).Append(',')
                .Append(row.CompletionTokens).Append(',')
                .Append(row.CostUsd.ToString("0.00000000", CultureInfo.InvariantCulture)).Append(',')
                .Append(row.SpentUsd.ToString("0.00000000", CultureInfo.InvariantCulture))
                .AppendLine();
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static Func<string, (decimal InPer1M, decimal OutPer1M)> LoadPrices(
        string appSettingsPath,
        params string[] models)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(appSettingsPath));
        var deployments = document.RootElement.GetProperty("Routing").GetProperty("deployments");
        var prices = new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase);
        foreach (var deployment in deployments.EnumerateObject())
        {
            var price = deployment.Value.GetProperty("price");
            prices[deployment.Name] = (
                price.TryGetProperty("inPer1M", out var input) ? input.GetDecimal() : 0m,
                price.TryGetProperty("outPer1M", out var output) ? output.GetDecimal() : 0m);
        }

        return model => prices.TryGetValue(model, out var price)
            ? price
            : throw new InvalidOperationException(
                $"No price for model '{model}'. Configure it under Routing:deployments in appsettings.json.");
    }
}
