using Shouldly;
using Triagent.Application.Llm;
using Xunit;

namespace Triagent.UnitTests;

public sealed class LlmJsonSchemaValidatorTests
{
    [Fact]
    public void Accepts_valid_contract_examples()
    {
        LlmJsonSchemaValidator.Validate(LlmTestHelpers.ValidClassificationJson, LlmOutputSchemas.Classification.JsonSchema).ShouldBeEmpty();
        LlmJsonSchemaValidator.Validate(LlmTestHelpers.ValidPlanJson, LlmOutputSchemas.Plan.JsonSchema).ShouldBeEmpty();
        LlmJsonSchemaValidator.Validate(LlmTestHelpers.ValidComposeJson, LlmOutputSchemas.Compose.JsonSchema).ShouldBeEmpty();
    }

    [Fact]
    public void Rejects_enum_values_with_property_path()
    {
        var errors = LlmJsonSchemaValidator.Validate(LlmTestHelpers.InvalidClassificationJson, LlmOutputSchemas.Classification.JsonSchema);

        errors.ShouldContain(error => error.StartsWith("$.category:", StringComparison.Ordinal) && error.Contains("not one of the allowed values"));
    }

    [Fact]
    public void Reports_each_missing_required_property()
    {
        var errors = LlmJsonSchemaValidator.Validate("""{"category":"order_status"}""", LlmOutputSchemas.Classification.JsonSchema);

        errors.Count.ShouldBe(6);
        foreach (var property in new[] { "priority", "sentiment", "language", "confidence", "summary", "needs_human_reason" })
            errors.ShouldContain($"$: missing required property '{property}'.");
    }

    [Fact]
    public void Rejects_additional_properties()
    {
        var json = LlmTestHelpers.ValidClassificationJson.TrimEnd('}') + ""","extra":1}""";

        var errors = LlmJsonSchemaValidator.Validate(json, LlmOutputSchemas.Classification.JsonSchema);

        errors.ShouldContain("$: unexpected property 'extra'.");
    }

    [Fact]
    public void Rejects_plan_tools_outside_the_allowlisted_enum()
    {
        const string json = """{"actions":[{"tool":"crm.delete_customer","args":{},"rationale":"Delete the customer."}],"escalate":false,"escalation_reason":null,"confidence":0.9}""";

        var errors = LlmJsonSchemaValidator.Validate(json, LlmOutputSchemas.Plan.JsonSchema);

        errors.ShouldContain("$.actions[0].tool: value is not one of the allowed values.");
    }

    [Fact]
    public void Rejects_more_than_three_plan_actions()
    {
        var action = """{"tool":"helpdesk.add_internal_note","args":{},"rationale":"Note."}""";
        var json = $$"""{"actions":[{{action}},{{action}},{{action}},{{action}}],"escalate":false,"escalation_reason":null,"confidence":0.9}""";

        var errors = LlmJsonSchemaValidator.Validate(json, LlmOutputSchemas.Plan.JsonSchema);

        errors.ShouldContain("$.actions: array must contain at most 3 item(s).");
    }

    [Fact]
    public void Enforces_numeric_bounds_string_lengths_and_nullable_types()
    {
        var tooConfident = LlmTestHelpers.ValidClassificationJson.Replace("\"confidence\":0.9", "\"confidence\":1.5");
        LlmJsonSchemaValidator.Validate(tooConfident, LlmOutputSchemas.Classification.JsonSchema)
            .ShouldContain("$.confidence: number is above the maximum 1.");

        var negative = LlmTestHelpers.ValidClassificationJson.Replace("\"confidence\":0.9", "\"confidence\":-0.1");
        LlmJsonSchemaValidator.Validate(negative, LlmOutputSchemas.Classification.JsonSchema)
            .ShouldContain("$.confidence: number is below the minimum 0.");

        var longSummary = LlmTestHelpers.ValidClassificationJson.Replace("\"Where is my order?\"", "\"" + new string('x', 281) + "\"");
        LlmJsonSchemaValidator.Validate(longSummary, LlmOutputSchemas.Classification.JsonSchema)
            .ShouldContain("$.summary: string exceeds maximum length 280.");

        var wrongNullable = LlmTestHelpers.ValidClassificationJson.Replace("\"needs_human_reason\":null", "\"needs_human_reason\":42");
        LlmJsonSchemaValidator.Validate(wrongNullable, LlmOutputSchemas.Classification.JsonSchema)
            .ShouldContain("$.needs_human_reason: expected one of types ['string', 'null'] but found number.");

        LlmJsonSchemaValidator.Validate("""{"reply_subject":"","reply_body":"Body","internal_note":""}""", LlmOutputSchemas.Compose.JsonSchema)
            .ShouldContain("$.reply_subject: string is shorter than minimum length 1.");
    }

    [Fact]
    public void Rejects_non_json_output()
    {
        LlmJsonSchemaValidator.Validate("not json", LlmOutputSchemas.Classification.JsonSchema)
            .ShouldBe(["Output is not valid JSON."]);
    }

    [Fact]
    public void Fails_closed_on_unsupported_schema_keywords_and_invalid_schema_json()
    {
        Should.Throw<NotSupportedException>(() =>
            LlmJsonSchemaValidator.Validate("{}", """{"type":"object","oneOf":[]}"""));
        Should.Throw<NotSupportedException>(() =>
            LlmJsonSchemaValidator.Validate("{}", """{"type":"object","properties":{"x":{"type":"string","format":"email"}}}"""));
        Should.Throw<InvalidOperationException>(() =>
            LlmJsonSchemaValidator.Validate("{}", "not json"));
    }
}
