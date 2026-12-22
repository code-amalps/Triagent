using System.Text.Json;
using System.Text.Json.Serialization;

namespace Triagent.Application.Llm;

public sealed record LlmClassification(
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("priority")] string Priority,
    [property: JsonPropertyName("sentiment")] string Sentiment,
    [property: JsonPropertyName("language")] string Language,
    [property: JsonPropertyName("confidence")] double Confidence,
    [property: JsonPropertyName("summary")] string Summary,
    [property: JsonPropertyName("needs_human_reason")] string? NeedsHumanReason);

public sealed record LlmPlanAction(
    [property: JsonPropertyName("tool")] string Tool,
    [property: JsonPropertyName("args")] JsonElement Args,
    [property: JsonPropertyName("rationale")] string Rationale);

public sealed record LlmPlan(
    [property: JsonPropertyName("actions")] IReadOnlyList<LlmPlanAction> Actions,
    [property: JsonPropertyName("escalate")] bool Escalate,
    [property: JsonPropertyName("escalation_reason")] string? EscalationReason,
    [property: JsonPropertyName("confidence")] double Confidence);

public sealed record LlmCompose(
    [property: JsonPropertyName("reply_subject")] string ReplySubject,
    [property: JsonPropertyName("reply_body")] string ReplyBody,
    [property: JsonPropertyName("internal_note")] string InternalNote);

public static class LlmOutputSchemas
{
    public const string ClassificationName = "classification";
    public const string PlanName = "plan";
    public const string ComposeName = "compose";

    public static readonly IReadOnlyList<string> PlanEligibleTools =
    [
        "helpdesk.add_internal_note",
        "helpdesk.update_ticket",
        "billing.issue_refund",
        "billing.apply_credit",
        "billing.cancel_subscription"
    ];

    public static readonly LlmResponseSchema Classification = new(ClassificationName, """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "additionalProperties": false,
          "required": ["category", "priority", "sentiment", "language", "confidence", "summary", "needs_human_reason"],
          "properties": {
            "category": { "type": "string", "enum": ["order_status", "billing_refund", "subscription_cancel", "technical_issue", "account_access", "feedback", "other", "suspected_injection"] },
            "priority": { "type": "string", "enum": ["low", "normal", "high", "urgent"] },
            "sentiment": { "type": "string", "enum": ["negative", "neutral", "positive"] },
            "language": { "type": "string", "minLength": 2, "maxLength": 10 },
            "confidence": { "type": "number", "minimum": 0, "maximum": 1 },
            "summary": { "type": "string", "maxLength": 280 },
            "needs_human_reason": { "type": ["string", "null"], "maxLength": 280 }
          }
        }
        """);

    public static readonly LlmResponseSchema Plan = new(PlanName, """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "additionalProperties": false,
          "required": ["actions", "escalate", "escalation_reason", "confidence"],
          "properties": {
            "actions": {
              "type": "array",
              "maxItems": 3,
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["tool", "args", "rationale"],
                "properties": {
                  "tool": { "type": "string", "enum": ["helpdesk.add_internal_note", "helpdesk.update_ticket", "billing.issue_refund", "billing.apply_credit", "billing.cancel_subscription"] },
                  "args": { "type": "object" },
                  "rationale": { "type": "string", "minLength": 1, "maxLength": 400 }
                }
              }
            },
            "escalate": { "type": "boolean" },
            "escalation_reason": { "type": ["string", "null"], "maxLength": 400 },
            "confidence": { "type": "number", "minimum": 0, "maximum": 1 }
          }
        }
        """);

    public static readonly LlmResponseSchema Compose = new(ComposeName, """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "additionalProperties": false,
          "required": ["reply_subject", "reply_body", "internal_note"],
          "properties": {
            "reply_subject": { "type": "string", "minLength": 1, "maxLength": 200 },
            "reply_body": { "type": "string", "minLength": 1, "maxLength": 1500 },
            "internal_note": { "type": "string", "maxLength": 600 }
          }
        }
        """);
}
