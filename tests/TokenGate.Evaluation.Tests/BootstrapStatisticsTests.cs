using FluentAssertions;
using TokenGate.Evaluation.Evaluation;

namespace TokenGate.Evaluation.Tests;

public sealed class BootstrapStatisticsTests
{
    [Fact]
    public void Computes_mean_and_sample_standard_deviation()
    {
        var values = new[] { 1d, 2d, 3d, 4d, 5d };

        var ci = BootstrapStatistics.MeanConfidenceInterval(values);

        ci.Mean.Should().Be(3);
        ci.StandardDeviation.Should().BeApproximately(1.5811, 0.0001);
        ci.SampleSize.Should().Be(5);
        ci.Lower.Should().BeLessThan(ci.Mean);
        ci.Upper.Should().BeGreaterThan(ci.Mean);
    }

    [Fact]
    public void Bootstrap_interval_is_deterministic_for_the_same_input()
    {
        var values = new[] { 2d, 4d, 3d, 5d, 1d, 4d, 3d, 2d };

        var first = BootstrapStatistics.MeanConfidenceInterval(values);
        var second = BootstrapStatistics.MeanConfidenceInterval(values);

        first.Should().Be(second);
    }

    [Fact]
    public void Empty_input_returns_zeroes()
    {
        var ci = BootstrapStatistics.MeanConfidenceInterval([]);

        ci.Should().Be(new ConfidenceInterval(0, 0, 0, 0, 0));
    }

    [Fact]
    public void Single_value_has_a_degenerate_interval()
    {
        var ci = BootstrapStatistics.MeanConfidenceInterval([4d]);

        ci.Mean.Should().Be(4);
        ci.Lower.Should().Be(4);
        ci.Upper.Should().Be(4);
        ci.StandardDeviation.Should().Be(0);
    }

    [Fact]
    public void Percentile_uses_nearest_rank_interpolation()
    {
        var sorted = new[] { 1d, 2d, 3d, 4d };

        BootstrapStatistics.PercentileSorted(sorted, 0.5).Should().Be(2.5);
        BootstrapStatistics.Percentile(sorted, 0.95).Should().BeApproximately(3.85, 0.0001);
    }
}
