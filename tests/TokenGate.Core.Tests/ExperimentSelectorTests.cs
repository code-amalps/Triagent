using FluentAssertions;
using TokenGate.Core.Configuration;
using TokenGate.Core.Routing;

namespace TokenGate.Core.Tests;

public sealed class ExperimentSelectorTests
{
    [Fact]
    public void A_fifty_fifty_split_stays_within_five_points_over_two_thousand_users()
    {
        var experiment = new ExperimentConfig
        {
            Variants = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["control"] = 50,
                ["treatment"] = 50
            }
        };

        var control = 0;
        const int total = 2_000;
        for (var i = 0; i < total; i++)
        {
            var variant = ExperimentSelector.Select(experiment, $"user-{i}");
            if (variant == "control")
            {
                control++;
            }
        }

        var share = control / (double)total;
        share.Should().BeInRange(0.45, 0.55);
    }

    [Fact]
    public void The_selection_is_sticky_for_the_same_key()
    {
        var experiment = new ExperimentConfig
        {
            Variants = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["control"] = 30,
                ["treatment"] = 70
            }
        };

        var first = ExperimentSelector.Select(experiment, "tenant:user:123");
        var second = ExperimentSelector.Select(experiment, "tenant:user:123");

        second.Should().Be(first);
    }

    [Fact]
    public void A_weighted_split_tracks_the_configured_ratio()
    {
        var experiment = new ExperimentConfig
        {
            Variants = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["cheap"] = 90,
                ["premium"] = 10
            }
        };

        var cheap = 0;
        const int total = 2_000;
        for (var i = 0; i < total; i++)
        {
            if (ExperimentSelector.Select(experiment, $"user-{i}") == "cheap")
            {
                cheap++;
            }
        }

        (cheap / (double)total).Should().BeInRange(0.85, 0.95);
    }

    [Fact]
    public void An_experiment_without_variants_selects_nothing()
    {
        ExperimentSelector.Select(new ExperimentConfig(), "any").Should().BeNull();
    }
}
