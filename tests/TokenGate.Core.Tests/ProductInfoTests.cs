using FluentAssertions;
using TokenGate.Core;

namespace TokenGate.Core.Tests;

public sealed class ProductInfoTests
{
    [Fact]
    public void Product_constants_are_stable()
    {
        ProductInfo.Name.Should().Be("TokenGate");
        ProductInfo.KeyPrefix.Should().Be("tg_");
        ProductInfo.HeaderPrefix.Should().Be("x-tg-");
        ProductInfo.VirtualAliases.Should().BeEquivalentTo(["tg-auto", "tg-cheap", "tg-premium"]);
    }

    [Fact]
    public void Headers_derive_from_the_single_prefix()
    {
        TokenGateHeaders.RequestId.Should().Be("x-tg-request-id");
        TokenGateHeaders.CostUsd.Should().Be("x-tg-cost-usd");
        TokenGateHeaders.ModelUsed.Should().Be("x-tg-model-used");
    }
}
