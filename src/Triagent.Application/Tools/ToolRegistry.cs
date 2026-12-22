using System.Diagnostics.CodeAnalysis;

namespace Triagent.Application.Tools;

/// <summary>
/// Code-defined tool registry from docs/06-AGENT-DESIGN.md section 4.
/// Anything not listed here does not exist for the agent.
/// </summary>
public static class ToolRegistry
{
    public static readonly IReadOnlyList<ToolDefinition> All =
    [
        new(
            "crm.find_customer",
            "crm",
            ToolRiskLevels.Read,
            false,
            "Find the verified customer record by email.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["email"],
              "properties": {
                "email": { "type": "string", "minLength": 3, "maxLength": 256, "pattern": "^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$" }
              }
            }
            """),
        new(
            "billing.get_orders",
            "billing",
            ToolRiskLevels.Read,
            false,
            "List the most recent orders for a customer.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["customer_id"],
              "properties": {
                "customer_id": { "type": "string", "minLength": 1, "maxLength": 200 },
                "limit": { "type": "integer", "minimum": 1, "maximum": 10 }
              }
            }
            """),
        new(
            "billing.get_subscription",
            "billing",
            ToolRiskLevels.Read,
            false,
            "Find the active subscription for a customer.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["customer_id"],
              "properties": {
                "customer_id": { "type": "string", "minLength": 1, "maxLength": 200 }
              }
            }
            """),
        new(
            "helpdesk.get_ticket",
            "helpdesk",
            ToolRiskLevels.Read,
            false,
            "Read a helpdesk ticket by id.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["ticket_id"],
              "properties": {
                "ticket_id": { "type": "string", "minLength": 1, "maxLength": 200 }
              }
            }
            """),
        new(
            "kb.search",
            "internal",
            ToolRiskLevels.Read,
            false,
            "Search the tenant knowledge base using PostgreSQL full-text search.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["query"],
              "properties": {
                "query": { "type": "string", "minLength": 1, "maxLength": 300, "pattern": "\\S" },
                "top_k": { "type": "integer", "minimum": 1, "maximum": 5 }
              }
            }
            """),
        new(
            "helpdesk.add_internal_note",
            "helpdesk",
            ToolRiskLevels.WriteLow,
            true,
            "Add an internal note to a helpdesk ticket.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["ticket_id", "note"],
              "properties": {
                "ticket_id": { "type": "string", "minLength": 1, "maxLength": 200 },
                "note": { "type": "string", "minLength": 1, "maxLength": 4000 }
              }
            }
            """),
        new(
            "helpdesk.update_ticket",
            "helpdesk",
            ToolRiskLevels.WriteLow,
            true,
            "Update helpdesk ticket status, priority, or tags.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["ticket_id"],
              "properties": {
                "ticket_id": { "type": "string", "minLength": 1, "maxLength": 200 },
                "status": { "type": "string", "minLength": 1, "maxLength": 40 },
                "priority": { "type": "string", "minLength": 1, "maxLength": 40 },
                "add_tags": {
                  "type": "array",
                  "maxItems": 50,
                  "items": { "type": "string", "minLength": 1, "maxLength": 80 }
                }
              }
            }
            """),
        new(
            "helpdesk.add_reply",
            "helpdesk",
            ToolRiskLevels.WriteMedium,
            false,
            "Add a customer-facing reply to a helpdesk ticket.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["ticket_id", "body"],
              "properties": {
                "ticket_id": { "type": "string", "minLength": 1, "maxLength": 200 },
                "body": { "type": "string", "minLength": 1, "maxLength": 4000 }
              }
            }
            """),
        new(
            "email.send",
            "email",
            ToolRiskLevels.WriteMedium,
            false,
            "Send a customer-facing email.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["to", "subject", "body"],
              "properties": {
                "to": { "type": "string", "minLength": 3, "maxLength": 256, "pattern": "^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$" },
                "subject": { "type": "string", "minLength": 1, "maxLength": 200 },
                "body": { "type": "string", "minLength": 1, "maxLength": 5000 }
              }
            }
            """),
        new(
            "billing.issue_refund",
            "billing",
            ToolRiskLevels.WriteHigh,
            true,
            "Issue a refund for a delivered order.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["order_id", "amount", "currency", "reason_code"],
              "properties": {
                "order_id": { "type": "string", "minLength": 1, "maxLength": 200 },
                "amount": { "type": "number", "minimum": 0.01 },
                "currency": { "type": "string", "pattern": "^[A-Z]{3}$" },
                "reason_code": { "type": "string", "enum": ["damaged", "not_as_described", "late_delivery", "duplicate_charge", "other"] }
              }
            }
            """),
        new(
            "billing.apply_credit",
            "billing",
            ToolRiskLevels.WriteHigh,
            true,
            "Apply an account credit for a customer.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["customer_id", "amount", "currency", "reason_code"],
              "properties": {
                "customer_id": { "type": "string", "minLength": 1, "maxLength": 200 },
                "amount": { "type": "number", "minimum": 0.01 },
                "currency": { "type": "string", "pattern": "^[A-Z]{3}$" },
                "reason_code": { "type": "string", "minLength": 1, "maxLength": 80 }
              }
            }
            """),
        new(
            "billing.cancel_subscription",
            "billing",
            ToolRiskLevels.WriteHigh,
            true,
            "Cancel a customer subscription immediately or at the period end.",
            """
            {
              "type": "object",
              "additionalProperties": false,
              "required": ["subscription_id", "effective", "reason_code"],
              "properties": {
                "subscription_id": { "type": "string", "minLength": 1, "maxLength": 200 },
                "effective": { "type": "string", "enum": ["now", "period_end"] },
                "reason_code": { "type": "string", "minLength": 1, "maxLength": 80 }
              }
            }
            """)
    ];

    private static readonly IReadOnlyDictionary<string, ToolDefinition> ByName =
        All.ToDictionary(tool => tool.Name, StringComparer.Ordinal);

    public static readonly IReadOnlyList<string> PlanEligibleNames =
        All.Where(tool => tool.PlanEligible).Select(tool => tool.Name).ToArray();

    public static bool TryGet(string name, [NotNullWhen(true)] out ToolDefinition? definition) =>
        ByName.TryGetValue(name, out definition);

    public static ToolDefinition? Find(string name) =>
        ByName.GetValueOrDefault(name);
}
