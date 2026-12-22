using System.Text.Json;
using Shouldly;
using Triagent.Application.Llm;
using Triagent.Application.Tools;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ToolRegistryTests
{
    private static readonly (string Name, string Connector, string Risk, bool PlanEligible)[] ExpectedTools =
    [
        ("crm.find_customer", "crm", ToolRiskLevels.Read, false),
        ("billing.get_orders", "billing", ToolRiskLevels.Read, false),
        ("billing.get_subscription", "billing", ToolRiskLevels.Read, false),
        ("helpdesk.get_ticket", "helpdesk", ToolRiskLevels.Read, false),
        ("kb.search", "internal", ToolRiskLevels.Read, false),
        ("helpdesk.add_internal_note", "helpdesk", ToolRiskLevels.WriteLow, true),
        ("helpdesk.update_ticket", "helpdesk", ToolRiskLevels.WriteLow, true),
        ("helpdesk.add_reply", "helpdesk", ToolRiskLevels.WriteMedium, false),
        ("email.send", "email", ToolRiskLevels.WriteMedium, false),
        ("billing.issue_refund", "billing", ToolRiskLevels.WriteHigh, true),
        ("billing.apply_credit", "billing", ToolRiskLevels.WriteHigh, true),
        ("billing.cancel_subscription", "billing", ToolRiskLevels.WriteHigh, true)
    ];

    private static readonly Dictionary<string, string> ValidArgs = new(StringComparer.Ordinal)
    {
        ["crm.find_customer"] = """{"email":"alice@example.test"}""",
        ["billing.get_orders"] = """{"customer_id":"customer-1","limit":3}""",
        ["billing.get_subscription"] = """{"customer_id":"customer-1"}""",
        ["helpdesk.get_ticket"] = """{"ticket_id":"ticket-1"}""",
        ["kb.search"] = """{"query":"refund policy","top_k":2}""",
        ["helpdesk.add_internal_note"] = """{"ticket_id":"ticket-1","note":"Checked the order."}""",
        ["helpdesk.update_ticket"] = """{"ticket_id":"ticket-1","status":"Triaging","priority":"High","add_tags":["billing"]}""",
        ["helpdesk.add_reply"] = """{"ticket_id":"ticket-1","body":"Hello from support."}""",
        ["email.send"] = """{"to":"alice@example.test","subject":"Re: order","body":"Hello from support."}""",
        ["billing.issue_refund"] = """{"order_id":"order-1","amount":10.5,"currency":"USD","reason_code":"damaged"}""",
        ["billing.apply_credit"] = """{"customer_id":"customer-1","amount":5,"currency":"USD","reason_code":"goodwill"}""",
        ["billing.cancel_subscription"] = """{"subscription_id":"subscription-1","effective":"period_end","reason_code":"customer_request"}"""
    };

    [Fact]
    public void Registry_matches_the_documented_tool_contract()
    {
        ToolRegistry.All.Select(tool => (tool.Name, tool.Connector, tool.Risk, tool.PlanEligible))
            .ShouldBe(ExpectedTools);
        ToolRegistry.All.Select(tool => tool.Name).Distinct(StringComparer.Ordinal).Count().ShouldBe(ExpectedTools.Length);
        ToolRegistry.PlanEligibleNames.ShouldBe(
        [
            "helpdesk.add_internal_note", "helpdesk.update_ticket",
            "billing.issue_refund", "billing.apply_credit", "billing.cancel_subscription"
        ]);
        ToolRegistry.All.ShouldAllBe(tool => !string.IsNullOrWhiteSpace(tool.Description));
    }

    [Fact]
    public void Registry_is_the_single_source_for_plan_eligibility()
    {
        LlmOutputSchemas.PlanEligibleTools.ShouldBe(ToolRegistry.PlanEligibleNames);

        using var schema = JsonDocument.Parse(LlmOutputSchemas.Plan.JsonSchema);
        var enumValues = schema.RootElement
            .GetProperty("properties").GetProperty("actions").GetProperty("items")
            .GetProperty("properties").GetProperty("tool").GetProperty("enum")
            .EnumerateArray().Select(item => item.GetString()!).ToArray();
        enumValues.ShouldBe(ToolRegistry.PlanEligibleNames);
    }

    [Fact]
    public void Approval_gating_is_derived_from_risk()
    {
        foreach (var tool in ToolRegistry.All)
        {
            new[] { ToolRiskLevels.Read, ToolRiskLevels.WriteLow, ToolRiskLevels.WriteMedium, ToolRiskLevels.WriteHigh }
                .ShouldContain(tool.Risk);
            tool.RequiresApprovalByDefault.ShouldBe(tool.Risk is ToolRiskLevels.WriteMedium or ToolRiskLevels.WriteHigh);
            tool.Connector.ShouldNotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void Schemas_are_supported_and_validate_documented_examples()
    {
        foreach (var tool in ToolRegistry.All)
        {
            using (var _ = JsonDocument.Parse(tool.ArgsSchemaJson)) { }
            LlmJsonSchemaValidator.Validate("{}", tool.ArgsSchemaJson).ShouldNotBeEmpty($"{tool.Name} must declare required arguments.");
            LlmJsonSchemaValidator.Validate(ValidArgs[tool.Name], tool.ArgsSchemaJson).ShouldBeEmpty($"{tool.Name} valid example should pass.");
        }
    }

    [Theory]
    [InlineData("crm.find_customer", """{"email":"not-an-email"}""")]
    [InlineData("billing.get_orders", """{"customer_id":"customer-1","limit":11}""")]
    [InlineData("billing.get_orders", """{"customer_id":"customer-1","unexpected":true}""")]
    [InlineData("kb.search", """{"query":"   "}""")]
    [InlineData("kb.search", """{"query":"refund","top_k":6}""")]
    [InlineData("helpdesk.add_internal_note", """{"ticket_id":"ticket-1"}""")]
    [InlineData("billing.issue_refund", """{"order_id":"order-1","amount":10,"currency":"USD"}""")]
    [InlineData("billing.issue_refund", """{"order_id":"order-1","amount":10,"currency":"usd","reason_code":"damaged"}""")]
    [InlineData("billing.cancel_subscription", """{"subscription_id":"subscription-1","reason_code":"customer_request"}""")]
    [InlineData("billing.cancel_subscription", """{"subscription_id":"subscription-1","effective":"later","reason_code":"customer_request"}""")]
    public void Schemas_reject_invalid_arguments(string toolName, string json)
    {
        var definition = ToolRegistry.Find(toolName)!;

        LlmJsonSchemaValidator.Validate(json, definition.ArgsSchemaJson).ShouldNotBeEmpty();
    }
}
