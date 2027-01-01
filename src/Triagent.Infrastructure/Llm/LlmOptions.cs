using Triagent.Application.Llm;

namespace Triagent.Infrastructure.Llm;

public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    public string Provider { get; set; } = LlmProviders.HeuristicMock;
    public string? BaseUrl { get; set; }
    public string? ApiKey { get; set; }
    public string? Model { get; set; }
    public string? Endpoint { get; set; }
    public string? Deployment { get; set; }
    public string ApiVersion { get; set; } = "2024-10-21";
    public bool UseEntraAuth { get; set; }
    public bool StorePrompts { get; set; }
    public bool UseJsonSchema { get; set; } = true;
    public int MaxRetries { get; set; } = 2;
    public int RetryBaseDelayMs { get; set; } = 200;
    public int TimeoutSeconds { get; set; } = 30;
    public int CircuitBreakerFailureThreshold { get; set; } = 5;
    public int CircuitBreakerBreakSeconds { get; set; } = 30;
    public string? FallbackProvider { get; set; }
    public string? FallbackBaseUrl { get; set; }
    public string? FallbackApiKey { get; set; }
    public string? FallbackModel { get; set; }
    public string? FallbackEndpoint { get; set; }
    public string? FallbackDeployment { get; set; }
    public string? FallbackApiVersion { get; set; }
    public bool FallbackUseEntraAuth { get; set; }
    public Dictionary<string, LlmModelPrice> Pricing { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public TimeSpan Timeout => TimeSpan.FromSeconds(TimeoutSeconds > 0 ? TimeoutSeconds : 30);
}

public sealed class LlmModelPrice
{
    public decimal InputPerMillionUsd { get; set; }
    public decimal OutputPerMillionUsd { get; set; }
}

public sealed record LlmPriceResult(decimal CostUsd, bool PricingConfigured);

public sealed class LlmPriceTable
{
    private readonly Dictionary<string, LlmModelPrice> _prices;

    public LlmPriceTable(LlmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _prices = new Dictionary<string, LlmModelPrice>(StringComparer.OrdinalIgnoreCase);
        if (options.Pricing is null) return;
        foreach (var (model, price) in options.Pricing)
        {
            if (string.IsNullOrWhiteSpace(model) || price is null) continue;
            if (price.InputPerMillionUsd < 0 || price.OutputPerMillionUsd < 0)
                throw new InvalidOperationException($"LLM price for model '{model}' cannot be negative.");
            _prices[model.Trim()] = price;
        }
    }

    public LlmPriceResult Price(string? model, int promptTokens, int completionTokens)
    {
        if (string.IsNullOrWhiteSpace(model) || !_prices.TryGetValue(model.Trim(), out var price))
            return new LlmPriceResult(0m, false);

        var safePromptTokens = Math.Max(0, promptTokens);
        var safeCompletionTokens = Math.Max(0, completionTokens);
        var cost = (safePromptTokens / 1_000_000m) * price.InputPerMillionUsd
            + (safeCompletionTokens / 1_000_000m) * price.OutputPerMillionUsd;
        return new LlmPriceResult(Math.Round(cost, 6, MidpointRounding.AwayFromZero), true);
    }
}
