using FluentAssertions;
using TokenGate.Core.Configuration;
using TokenGate.Core.Routing;

namespace TokenGate.Core.Tests;

public sealed class RoutingConfigValidatorTests
{
    [Fact]
    public void A_well_formed_config_has_no_errors()
    {
        var errors = RoutingConfigValidator.Validate(ValidOptions());

        errors.Should().BeEmpty();
    }

    [Fact]
    public void An_alias_pointing_at_an_unknown_target_is_rejected()
    {
        var options = ValidOptions();
        options.Aliases["tg-auto"].Chain = ["missing"];

        var errors = RoutingConfigValidator.Validate(options);

        errors.Should().ContainSingle().Which.Should().Contain("does not exist");
    }

    [Fact]
    public void A_policy_cycle_is_rejected()
    {
        var options = ValidOptions();
        options.Aliases["tg-a"] = new AliasConfig { Chain = ["tg-b"] };
        options.Aliases["tg-b"] = new AliasConfig { Chain = ["tg-a"] };

        var errors = RoutingConfigValidator.Validate(options);

        errors.Should().Contain(error => error.Contains("cycle"));
    }

    [Fact]
    public void An_experiment_with_a_non_positive_weight_is_rejected()
    {
        var options = ValidOptions();
        options.Experiments["split"].Variants["mock-small"] = 0;

        var errors = RoutingConfigValidator.Validate(options);

        errors.Should().Contain(error => error.Contains("positive weight"));
    }

    [Fact]
    public void A_negative_price_is_rejected()
    {
        var options = ValidOptions();
        options.Deployments["mock-small"].Price.InPer1M = -1m;

        var errors = RoutingConfigValidator.Validate(options);

        errors.Should().Contain(error => error.Contains("negative price"));
    }

    private static RoutingOptions ValidOptions()
    {
        var options = new RoutingOptions
        {
            DefaultDeployment = "mock-small"
        };
        options.Deployments["mock-small"] = new DeploymentConfig { Model = "mock-small" };
        options.Deployments["mock-large"] = new DeploymentConfig { Model = "mock-large" };
        options.Aliases["tg-auto"] = new AliasConfig { Chain = ["mock-small", "mock-large"] };
        options.Policies["auto-v1"] = new PolicyConfig { Default = "mock-large" };
        options.Experiments["split"] = new ExperimentConfig
        {
            Variants = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["mock-small"] = 50,
                ["mock-large"] = 50
            }
        };
        return options;
    }
}
