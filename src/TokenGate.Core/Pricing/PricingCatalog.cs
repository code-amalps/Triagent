using TokenGate.Core.Models;

namespace TokenGate.Core.Pricing;

/// <summary>A per-million-token price that is effective from a point in time.</summary>
public sealed record PriceQuote(
    decimal InPer1MUsd,
    decimal OutPer1MUsd,
    decimal? CachedInPer1MUsd,
    DateTimeOffset EffectiveFrom);

/// <summary>
/// Resolves effective-dated prices for a deployment. Implementations may cache and must
/// fail open by returning <c>null</c> when the price store is unavailable.
/// </summary>
public interface IPricingCatalog
{
    Task<PriceQuote?> GetPriceAsync(string deployment, DateTimeOffset at, CancellationToken cancellationToken);

    void Invalidate();
}

/// <summary>Pure cost math shared by config pricing and the effective-dated catalog.</summary>
public static class PricingMath
{
    private const decimal Million = 1_000_000m;

    public static decimal CalculateCost(PriceQuote price, Usage? usage)
    {
        if (usage is null)
        {
            return 0m;
        }

        var cached = usage.PromptTokensDetails?.CachedTokens ?? 0;
        var uncachedPrompt = Math.Max(0, usage.PromptTokens - cached);
        var cachedPrice = price.CachedInPer1MUsd ?? price.InPer1MUsd;

        var input = (uncachedPrompt / Million) * price.InPer1MUsd;
        var cachedInput = (cached / Million) * cachedPrice;
        var output = (usage.CompletionTokens / Million) * price.OutPer1MUsd;

        return decimal.Round(input + cachedInput + output, 8, MidpointRounding.AwayFromZero);
    }
}
