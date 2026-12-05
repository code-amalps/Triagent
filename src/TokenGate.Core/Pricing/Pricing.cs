using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Core.Pricing;

/// <summary>Computes USD cost from token usage and the deployment's price table.</summary>
public interface IPricingService
{
    decimal CalculateCost(DeploymentConfig deployment, Usage? usage);
}

/// <summary>Price math using per-million-token rates. All money uses <see cref="decimal"/>.</summary>
public sealed class DeploymentPricingService : IPricingService
{
    private const decimal Million = 1_000_000m;

    public decimal CalculateCost(DeploymentConfig deployment, Usage? usage)
    {
        if (usage is null)
        {
            return 0m;
        }

        var cached = usage.PromptTokensDetails?.CachedTokens ?? 0;
        var uncachedPrompt = Math.Max(0, usage.PromptTokens - cached);
        var cachedPrice = deployment.Price.CachedInPer1M ?? deployment.Price.InPer1M;

        var input = (uncachedPrompt / Million) * deployment.Price.InPer1M;
        var cachedInput = (cached / Million) * cachedPrice;
        var output = (usage.CompletionTokens / Million) * deployment.Price.OutPer1M;

        return decimal.Round(input + cachedInput + output, 8, MidpointRounding.AwayFromZero);
    }
}
