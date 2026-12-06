using FluentAssertions;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;
using TokenGate.Core.Routing;

namespace TokenGate.Core.Tests;

public sealed class RoutingEngineTests
{
    private readonly RoutingEngine _engine = new();

    [Fact]
    public void A_bare_deployment_resolves_directly()
    {
        var options = Options();

        var decision = _engine.Resolve(options, Request("mock-small"), null, Headers());

        decision.DeploymentName.Should().Be("mock-small");
        decision.Reason.Should().Be("direct");
        decision.Chain.Should().ContainSingle();
    }

    [Fact]
    public void An_alias_chain_preserves_fallback_order()
    {
        var options = Options();
        options.Aliases["tg-cheap"] = new AliasConfig { Chain = ["mock-small", "mock-large"] };

        var decision = _engine.Resolve(options, Request("tg-cheap"), null, Headers());

        decision.DeploymentName.Should().Be("mock-small");
        decision.Reason.Should().Be("alias:tg-cheap");
        decision.Chain.Select(x => x.DeploymentName).Should().Equal("mock-small", "mock-large");
    }

    [Fact]
    public void A_tag_rule_wins_over_other_conditions()
    {
        var options = Options();
        options.Aliases["tg-auto"] = new AliasConfig { Policy = "auto-v1" };

        var decision = _engine.Resolve(
            options,
            Request("tg-auto", "short question"),
            null,
            Headers(("x-tg-tags", "reasoning")));

        decision.DeploymentName.Should().Be("mock-large");
        decision.Reason.Should().Be("policy:auto-v1:rule:1");
    }

    [Fact]
    public void An_extraction_tag_routes_to_the_cheap_deployment()
    {
        var options = Options();
        options.Aliases["tg-auto"] = new AliasConfig { Policy = "auto-v1" };

        var decision = _engine.Resolve(
            options,
            Request("tg-auto", "short question"),
            null,
            Headers(("x-tg-tags", "extraction")));

        decision.DeploymentName.Should().Be("mock-small");
        decision.Reason.Should().Be("policy:auto-v1:rule:0");
    }

    [Fact]
    public void A_short_prompt_without_tools_routes_to_the_cheap_deployment()
    {
        var options = Options();
        options.Aliases["tg-auto"] = new AliasConfig { Policy = "auto-v1" };

        var decision = _engine.Resolve(options, Request("tg-auto", "short"), null, Headers());

        decision.DeploymentName.Should().Be("mock-small");
        decision.Reason.Should().Be("policy:auto-v1:rule:2");
    }

    [Fact]
    public void A_request_with_tools_falls_through_to_the_policy_default()
    {
        var options = Options();
        options.Aliases["tg-auto"] = new AliasConfig { Policy = "auto-v1" };

        var request = Request("tg-auto", "short");
        request.Tools = [System.Text.Json.JsonSerializer.SerializeToElement(new { type = "function" })];

        var decision = _engine.Resolve(options, request, null, Headers());

        decision.DeploymentName.Should().Be("mock-large");
        decision.Reason.Should().Be("policy:auto-v1:default");
    }

    [Fact]
    public void A_header_rule_matches_the_configured_value()
    {
        var options = Options();
        options.Policies["headers"] = new PolicyConfig
        {
            Rules =
            [
                new PolicyRule
                {
                    When = new RuleCondition { Header = "x-tg-feature", HeaderValue = "vision" },
                    Use = "mock-large"
                }
            ],
            Default = "mock-small"
        };
        options.Aliases["tg-auto"] = new AliasConfig { Policy = "headers" };

        var matched = _engine.Resolve(
            options,
            Request("tg-auto"),
            null,
            Headers(("x-tg-feature", "vision")));
        var unmatched = _engine.Resolve(options, Request("tg-auto"), null, Headers());

        matched.DeploymentName.Should().Be("mock-large");
        unmatched.DeploymentName.Should().Be("mock-small");
    }

    [Fact]
    public void An_experiment_records_the_selected_variant()
    {
        var options = Options();
        options.Experiments["split"] = new ExperimentConfig
        {
            Variants = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["mock-small"] = 50,
                ["mock-large"] = 50
            }
        };
        options.Aliases["tg-auto"] = new AliasConfig { Experiment = "split" };

        var decision = _engine.Resolve(
            options,
            Request("tg-auto"),
            null,
            Headers(("x-tg-user", "user-42")));

        decision.Variant.Should().BeOneOf("mock-small", "mock-large");
        decision.Reason.Should().StartWith("experiment:split:");
        decision.DeploymentName.Should().Be(decision.Variant);
    }

    [Fact]
    public void The_same_sticky_user_always_lands_on_the_same_variant()
    {
        var options = Options();
        options.Experiments["split"] = new ExperimentConfig
        {
            Variants = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["mock-small"] = 50,
                ["mock-large"] = 50
            }
        };
        options.Aliases["tg-auto"] = new AliasConfig { Experiment = "split" };

        var first = _engine.Resolve(options, Request("tg-auto"), null, Headers(("x-tg-user", "user-42")));
        var second = _engine.Resolve(options, Request("tg-auto"), null, Headers(("x-tg-user", "user-42")));

        second.Variant.Should().Be(first.Variant);
    }

    [Fact]
    public void An_unknown_model_is_not_found()
    {
        var options = Options();

        var act = () => _engine.Resolve(options, Request("does-not-exist"), null, Headers());

        act.Should().Throw<GatewayException>()
            .Which.StatusCode.Should().Be(404);
    }

    [Fact]
    public void A_policy_override_replaces_the_alias_policy()
    {
        var options = Options();
        options.Aliases["tg-auto"] = new AliasConfig { Policy = "auto-v1" };

        var decision = _engine.Resolve(options, Request("tg-auto"), "headers", Headers());

        decision.DeploymentName.Should().Be("mock-small");
        decision.Reason.Should().Be("policy:headers:default");
    }

    [Fact]
    public void An_unknown_policy_override_is_a_client_error()
    {
        var options = Options();
        options.Aliases["tg-auto"] = new AliasConfig { Policy = "auto-v1" };

        var act = () => _engine.Resolve(options, Request("tg-auto"), "missing", Headers());

        act.Should().Throw<GatewayException>().Which.Code.Should().Be("unknown_policy");
    }

    private static RoutingOptions Options()
    {
        var options = new RoutingOptions();
        options.Deployments["mock-small"] = new DeploymentConfig { Model = "mock-small" };
        options.Deployments["mock-large"] = new DeploymentConfig { Model = "mock-large" };
        options.Policies["auto-v1"] = new PolicyConfig
        {
            Rules =
            [
                new PolicyRule { When = new RuleCondition { Tag = "extraction" }, Use = "mock-small" },
                new PolicyRule { When = new RuleCondition { Tag = "reasoning" }, Use = "mock-large" },
                new PolicyRule
                {
                    When = new RuleCondition { PromptTokensLt = 800, HasTools = false },
                    Use = "mock-small"
                }
            ],
            Default = "mock-large"
        };
        options.Policies["headers"] = new PolicyConfig { Default = "mock-small" };
        return options;
    }

    private static ChatRequest Request(string model, string prompt = "hello world") => new()
    {
        Model = model,
        Messages = [ChatMessage.Text("user", prompt)]
    };

    private static Dictionary<string, string> Headers(params (string Key, string Value)[] values)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
        {
            headers[key] = value;
        }

        return headers;
    }
}
