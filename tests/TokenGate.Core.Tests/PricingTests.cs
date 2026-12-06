using FluentAssertions;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;
using TokenGate.Core.Pricing;

namespace TokenGate.Core.Tests;

public sealed class PricingTests
{
    private readonly DeploymentPricingService _pricing = new();

    [Fact]
    public void Cost_is_computed_from_hand_checked_per_million_rates()
    {
        var deployment = new DeploymentConfig
        {
            Price = new PriceConfig { InPer1M = 0.15m, OutPer1M = 0.60m }
        };
        var usage = new Usage { PromptTokens = 1_000, CompletionTokens = 500, TotalTokens = 1_500 };

        var cost = _pricing.CalculateCost(deployment, usage);

        // 1,000 * 0.15 / 1,000,000 = 0.00015
        //   500 * 0.60 / 1,000,000 = 0.00030
        cost.Should().Be(0.00045m);
    }

    [Fact]
    public void Cached_prompt_tokens_use_the_cached_rate()
    {
        var deployment = new DeploymentConfig
        {
            Price = new PriceConfig { InPer1M = 0.15m, OutPer1M = 0.60m, CachedInPer1M = 0.075m }
        };
        var usage = new Usage
        {
            PromptTokens = 1_000,
            CompletionTokens = 500,
            TotalTokens = 1_500,
            PromptTokensDetails = new PromptTokensDetails { CachedTokens = 400 }
        };

        var cost = _pricing.CalculateCost(deployment, usage);

        // uncached 600 * 0.15 / 1M = 0.00009
        // cached   400 * 0.075 / 1M = 0.00003
        // output   500 * 0.60 / 1M = 0.00030
        cost.Should().Be(0.00042m);
    }

    [Fact]
    public void Missing_usage_costs_nothing()
    {
        _pricing.CalculateCost(new DeploymentConfig(), null).Should().Be(0m);
    }

    [Fact]
    public void Effective_price_math_uses_cached_rate_and_hand_checked_totals()
    {
        var quote = new PriceQuote(1.00m, 2.00m, 0.50m, DateTimeOffset.UtcNow);
        var usage = new Usage
        {
            PromptTokens = 1_000_000,
            CompletionTokens = 500_000,
            PromptTokensDetails = new PromptTokensDetails { CachedTokens = 400_000 }
        };

        var cost = PricingMath.CalculateCost(quote, usage);

        // uncached 600,000 * 1.00 / 1M = 0.60
        // cached   400,000 * 0.50 / 1M = 0.20
        // output   500,000 * 2.00 / 1M = 1.00
        cost.Should().Be(1.80m);
    }
}
