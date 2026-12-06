using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Core.Pricing;

/// <summary>Computes USD cost from token usage and a deployment's configured price.</summary>
public interface IPricingService
{
    decimal CalculateCost(DeploymentConfig deployment, Usage? usage);
}

/// <summary>Price math using per-million-token rates. All money uses <see cref="decimal"/>.</summary>
public sealed class DeploymentPricingService : IPricingService
{
    public decimal CalculateCost(DeploymentConfig deployment, Usage? usage)
    {
        var price = new PriceQuote(
            deployment.Price.InPer1M,
            deployment.Price.OutPer1M,
            deployment.Price.CachedInPer1M,
            DateTimeOffset.MinValue);

        return PricingMath.CalculateCost(price, usage);
    }
}
