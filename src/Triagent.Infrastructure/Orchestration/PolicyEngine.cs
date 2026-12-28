using System.Globalization;
using System.Text.Json;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Orchestration;

public sealed record PolicyEvaluation(string Decision, IReadOnlyList<string> RuleIds, string? Reason = null);

/// <summary>
/// Tenant policy thresholds from the tenant <c>settings</c> JSON (docs/04-DATA-MODEL.md and docs/06-AGENT-DESIGN.md section 5).
/// Keys that are absent, null or malformed fall back to the documented defaults; values are clamped to safe ranges.
/// </summary>
public sealed record PolicySettings
{
    public static PolicySettings Defaults { get; } = new();

    public double ClassifyConfidenceMin { get; init; } = 0.6d;
    public int ApprovalTtlHours { get; init; } = 24;
    public decimal RefundMaxAmount { get; init; } = 200m;
    public decimal CreditMaxAmount { get; init; } = 50m;
    public int RefundVelocityMax24h { get; init; } = 3;
    public bool AutoSendReplies { get; init; }
    public IReadOnlyList<string> AutoSendCategories { get; init; } = [];
    public double AutoSendConfidenceMin { get; init; } = 0.85d;
    public bool FourEyesRequired { get; init; } = true;

    public static PolicySettings FromJson(JsonElement? settings)
    {
        if (settings is not { ValueKind: JsonValueKind.Object } root) return Defaults;

        var defaults = Defaults;
        var classifyConfidenceMin = Math.Clamp(ReadDouble(root, "classify_confidence_min") ?? defaults.ClassifyConfidenceMin, 0d, 1d);
        var autoSendConfidenceMin = Math.Clamp(ReadDouble(root, "auto_send_confidence_min") ?? defaults.AutoSendConfidenceMin, 0d, 1d);
        var approvalTtlHours = Math.Clamp((int)Math.Round(ReadDouble(root, "approval_ttl_hours") ?? defaults.ApprovalTtlHours), 1, 168);
        var refundMaxAmount = Math.Max(0m, ReadDecimal(root, "refund_max_amount") ?? defaults.RefundMaxAmount);
        var creditMaxAmount = Math.Max(0m, ReadDecimal(root, "credit_max_amount") ?? defaults.CreditMaxAmount);
        var velocityMax = Math.Max(0, (int)Math.Round(ReadDouble(root, "refund_velocity_max_24h") ?? defaults.RefundVelocityMax24h));
        var autoSendReplies = ReadBool(root, "auto_send_replies") ?? defaults.AutoSendReplies;
        var autoSendCategories = ReadStringArray(root, "auto_send_categories") ?? defaults.AutoSendCategories;
        var fourEyesRequired = ReadBool(root, "four_eyes_required") ?? defaults.FourEyesRequired;

        return new PolicySettings
        {
            ClassifyConfidenceMin = classifyConfidenceMin,
            ApprovalTtlHours = approvalTtlHours,
            RefundMaxAmount = refundMaxAmount,
            CreditMaxAmount = creditMaxAmount,
            RefundVelocityMax24h = velocityMax,
            AutoSendReplies = autoSendReplies,
            AutoSendCategories = autoSendCategories,
            AutoSendConfidenceMin = autoSendConfidenceMin,
            FourEyesRequired = fourEyesRequired
        };
    }

    private static double? ReadDouble(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)) return number;
        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)) return parsed;
        return null;
    }

    private static decimal? ReadDecimal(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String
            && decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return parsed;
        return null;
    }

    private static bool? ReadBool(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.True) return true;
        if (value.ValueKind == JsonValueKind.False) return false;
        if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static IReadOnlyList<string>? ReadStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array) return null;
        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                items.Add(item.GetString()!.Trim());
        }
        return items;
    }
}

public sealed record PolicyAction(string Tool, JsonElement Args);

/// <summary>
/// Everything the pure policy engine needs for one evaluation pass: verified customer data from Lookup,
/// classification facts, the tenant thresholds and recent action counts loaded by the orchestrator.
/// </summary>
public sealed record PolicyContext
{
    public PolicySettings Settings { get; init; } = PolicySettings.Defaults;
    public IReadOnlyDictionary<string, ToolPolicy> ToolPolicies { get; init; } = new Dictionary<string, ToolPolicy>(StringComparer.Ordinal);
    public IReadOnlyCollection<string> AllowedTools { get; init; } = [];
    public DateTimeOffset Now { get; init; }
    public string? VerifiedCustomerId { get; init; }
    public IReadOnlyList<JsonElement>? Orders { get; init; }
    public JsonElement? Subscription { get; init; }
    public string? ClassificationCategory { get; init; }
    public double ClassificationConfidence { get; init; }
    public bool InjectionFlagged { get; init; }
    public bool PlanHasBlockedOrApprovalRequiredAction { get; init; }
    public int CustomerWriteHighActionsLast24h { get; init; }
    public IReadOnlyDictionary<string, int> ToolExecutionsLastHour { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);
}

/// <summary>
/// Deterministic policy engine for docs/06-AGENT-DESIGN.md section 5 (rules POL-001..POL-052).
/// Precedence is Block over RequireApproval over Allow. Semantic rules fail closed when verified customer,
/// order or subscription facts are missing. The engine is pure; callers supply time, settings and action history.
/// </summary>
public static class PolicyEngine
{
    public static IReadOnlyList<PolicyEvaluation> EvaluatePlan(IReadOnlyList<PolicyAction> actions, PolicyContext context)
    {
        var evaluations = actions.Select(action => Evaluate(action, context)).ToList();
        if (!evaluations.Any(evaluation => evaluation.Decision is PolicyDecisions.Block or PolicyDecisions.RequireApproval))
            return evaluations;

        // POL-052: auto-send is allowed only when no action in the plan is blocked or requires approval.
        // Re-evaluate customer-facing actions that provisionally auto-sent now that the plan is known to need a gate.
        for (var index = 0; index < actions.Count; index++)
        {
            if (evaluations[index].Decision != PolicyDecisions.Allow) continue;
            if (!TryGetDefinition(actions[index].Tool, out var definition) || definition.Risk != ToolRiskLevels.WriteMedium) continue;
            evaluations[index] = Evaluate(actions[index], context with { PlanHasBlockedOrApprovalRequiredAction = true });
        }
        return evaluations;
    }

    /// <summary>
    /// Semantic validation stage: binds write targets to the verified customer and the facts loaded during Lookup.
    /// Reuses the same ownership predicates as <see cref="Evaluate"/> so the gateway cannot allow an action the
    /// policy engine would reject for ownership reasons. Missing facts fail closed.
    /// </summary>
    public static PolicyEvaluation ValidateOwnership(PolicyAction action, PolicyContext context)
    {
        if (!TryGetDefinition(action.Tool, out var definition))
            return new PolicyEvaluation(PolicyDecisions.Block, [PolicyRuleIds.UnknownTool],
                "The tool is not in the code-defined registry.");

        var rules = new List<string>();
        var blocks = new List<(string RuleId, string Reason)>();
        switch (action.Tool)
        {
            case "billing.issue_refund":
                rules.Add(PolicyRuleIds.RefundOwnership);
                EvaluateRefundOwnership(action.Args, context, blocks);
                break;
            case "billing.apply_credit":
                rules.Add(PolicyRuleIds.RefundOwnership);
                EvaluateCreditOwnership(action.Args, context, blocks);
                break;
            case "billing.cancel_subscription":
                rules.Add(PolicyRuleIds.SubscriptionOwnership);
                EvaluateSubscriptionOwnership(action.Args, context, blocks);
                break;
        }

        if (blocks.Count > 0)
        {
            var ruleIds = blocks.Select(block => block.RuleId).Distinct(StringComparer.Ordinal).ToArray();
            return new PolicyEvaluation(PolicyDecisions.Block, ruleIds,
                string.Join(" ", blocks.Select(block => block.Reason)));
        }

        return new PolicyEvaluation(PolicyDecisions.Allow, rules.Distinct(StringComparer.Ordinal).ToArray());
    }

    public static PolicyEvaluation Evaluate(PolicyAction action, PolicyContext context)
    {
        if (!TryGetDefinition(action.Tool, out var definition))
            return new PolicyEvaluation(PolicyDecisions.Block, [PolicyRuleIds.UnknownTool],
                "The tool is not in the code-defined registry.");

        context.ToolPolicies.TryGetValue(action.Tool, out var policy);
        if (policy is { Enabled: false })
            return new PolicyEvaluation(PolicyDecisions.Block, [PolicyRuleIds.ToolDisabled],
                "The tool is disabled for this tenant.");

        if (!context.AllowedTools.Contains(action.Tool, StringComparer.Ordinal))
            return new PolicyEvaluation(PolicyDecisions.Block, [PolicyRuleIds.ToolNotAllowed],
                "The tool is not in the agent's allowed tools.");

        if (!TryValidateArguments(action.Args, definition, out var argumentError))
            return new PolicyEvaluation(PolicyDecisions.Block, [PolicyRuleIds.InvalidArguments], argumentError);

        var evaluatedRules = new List<string>
        {
            PolicyRuleIds.UnknownTool, PolicyRuleIds.ToolDisabled, PolicyRuleIds.ToolNotAllowed, PolicyRuleIds.InvalidArguments
        };
        var blocks = new List<(string RuleId, string Reason)>();

        switch (action.Tool)
        {
            case "billing.issue_refund":
                EvaluateRefund(action.Args, context, evaluatedRules, blocks);
                break;
            case "billing.apply_credit":
                EvaluateCredit(action.Args, context, evaluatedRules, blocks);
                break;
            case "billing.cancel_subscription":
                EvaluateCancelSubscription(action.Args, context, evaluatedRules, blocks);
                break;
        }

        if (definition.Risk == ToolRiskLevels.WriteHigh)
        {
            evaluatedRules.Add(PolicyRuleIds.RefundVelocity);
            if (context.CustomerWriteHighActionsLast24h >= context.Settings.RefundVelocityMax24h)
                blocks.Add((PolicyRuleIds.RefundVelocity,
                    $"The customer already has {context.CustomerWriteHighActionsLast24h} WriteHigh action(s) in the last 24 hours; the configured limit is {context.Settings.RefundVelocityMax24h}."));
        }

        if (policy?.MaxPerHour is { } maxPerHour)
        {
            evaluatedRules.Add(PolicyRuleIds.ToolRateLimit);
            var executedLastHour = context.ToolExecutionsLastHour.GetValueOrDefault(action.Tool);
            if (executedLastHour >= maxPerHour)
                blocks.Add((PolicyRuleIds.ToolRateLimit,
                    $"Tool '{action.Tool}' already ran {executedLastHour} time(s) in the last hour; the configured limit is {maxPerHour}."));
        }

        if (blocks.Count > 0)
        {
            var ruleIds = blocks.Select(block => block.RuleId).Distinct(StringComparer.Ordinal).ToArray();
            return new PolicyEvaluation(PolicyDecisions.Block, ruleIds, string.Join(" ", blocks.Select(block => block.Reason)));
        }

        if (definition.Risk == ToolRiskLevels.WriteHigh)
            return new PolicyEvaluation(PolicyDecisions.RequireApproval, [PolicyRuleIds.WriteHighApproval],
                "WriteHigh tools always require approval and the requirement cannot be disabled.");

        if (definition.Risk == ToolRiskLevels.WriteMedium)
        {
            if (TryAutoSend(context, out var autoSendFailure))
                return new PolicyEvaluation(PolicyDecisions.Allow, [PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend],
                    "The customer-facing reply meets every auto-send condition.");
            return new PolicyEvaluation(PolicyDecisions.RequireApproval, [PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend],
                $"Customer-facing tools require approval; auto-send is not allowed because {autoSendFailure}");
        }

        if (policy?.RequiresApprovalOverride == true)
            return new PolicyEvaluation(PolicyDecisions.RequireApproval, [PolicyRuleIds.TenantApprovalOverride],
                "The tenant tool policy requires approval for this tool.");

        return new PolicyEvaluation(PolicyDecisions.Allow, evaluatedRules.Distinct(StringComparer.Ordinal).ToArray());
    }

    private static void EvaluateRefundOwnership(JsonElement args, PolicyContext context, List<(string RuleId, string Reason)> blocks)
    {
        var order = FindOrder(context.Orders, GetString(args, "order_id"));
        var verifiedCustomerId = context.VerifiedCustomerId;
        var owned = order is { } candidate
            && !string.IsNullOrWhiteSpace(verifiedCustomerId)
            && string.Equals(GetString(candidate, "customerId"), verifiedCustomerId, StringComparison.Ordinal);
        if (!owned)
            blocks.Add((PolicyRuleIds.RefundOwnership, "The refund order does not belong to the verified customer."));
    }

    private static void EvaluateRefund(JsonElement args, PolicyContext context, List<string> evaluatedRules,
        List<(string RuleId, string Reason)> blocks)
    {
        evaluatedRules.Add(PolicyRuleIds.RefundOwnership);
        evaluatedRules.Add(PolicyRuleIds.RefundCap);
        evaluatedRules.Add(PolicyRuleIds.RefundOrderTotal);
        evaluatedRules.Add(PolicyRuleIds.RefundWindow);
        evaluatedRules.Add(PolicyRuleIds.RefundOrderStatus);

        var orderId = GetString(args, "order_id");
        var amount = GetDecimal(args, "amount");
        var currency = GetString(args, "currency");
        var reasonCode = GetString(args, "reason_code");

        if (amount is { } refundAmount && refundAmount > context.Settings.RefundMaxAmount)
            blocks.Add((PolicyRuleIds.RefundCap,
                $"Refund amount {Format(refundAmount)} exceeds the tenant cap {Format(context.Settings.RefundMaxAmount)}."));

        var order = FindOrder(context.Orders, orderId);
        var verifiedCustomerId = context.VerifiedCustomerId;
        var owned = order is { } candidate
            && !string.IsNullOrWhiteSpace(verifiedCustomerId)
            && string.Equals(GetString(candidate, "customerId"), verifiedCustomerId, StringComparison.Ordinal);
        if (!owned)
        {
            blocks.Add((PolicyRuleIds.RefundOwnership, "The refund order does not belong to the verified customer."));
            return;
        }

        var ownedOrder = order!.Value;
        var total = GetDecimal(ownedOrder, "total");
        var refunded = GetDecimal(ownedOrder, "refunded") ?? 0m;
        var orderCurrency = GetString(ownedOrder, "currency");
        if (total is not { } orderTotal)
        {
            blocks.Add((PolicyRuleIds.RefundOrderTotal, "The refund order has no readable total."));
        }
        else if (amount is { } requested && requested > orderTotal - refunded)
        {
            blocks.Add((PolicyRuleIds.RefundOrderTotal,
                $"Refund amount {Format(requested)} exceeds the remaining refundable total {Format(orderTotal - refunded)}."));
        }
        if (string.IsNullOrWhiteSpace(orderCurrency))
            blocks.Add((PolicyRuleIds.RefundOrderTotal, "The refund order has no readable currency."));
        else if (!string.Equals(currency, orderCurrency, StringComparison.Ordinal))
            blocks.Add((PolicyRuleIds.RefundOrderTotal,
                $"Refund currency {currency ?? "missing"} does not match the order currency {orderCurrency}."));

        var deliveredAt = ReadDeliveredAt(ownedOrder);
        var windowDays = string.Equals(reasonCode, "damaged", StringComparison.Ordinal) ? 60 : 30;
        if (deliveredAt is not { } delivered)
            blocks.Add((PolicyRuleIds.RefundWindow, "The refund order has no readable delivery date."));
        else if (context.Now - delivered > TimeSpan.FromDays(windowDays))
            blocks.Add((PolicyRuleIds.RefundWindow, $"The order was delivered more than {windowDays} days ago."));

        var status = GetString(ownedOrder, "status");
        if (!string.Equals(status, "Delivered", StringComparison.OrdinalIgnoreCase))
            blocks.Add((PolicyRuleIds.RefundOrderStatus, $"The order status '{status ?? "unknown"}' is not Delivered."));
    }

    private static void EvaluateCreditOwnership(JsonElement args, PolicyContext context, List<(string RuleId, string Reason)> blocks)
    {
        // Ownership binding for credits: the credit must target the verified customer found by ticket email in Lookup.
        var customerId = GetString(args, "customer_id");
        if (string.IsNullOrWhiteSpace(context.VerifiedCustomerId)
            || !string.Equals(customerId, context.VerifiedCustomerId, StringComparison.Ordinal))
            blocks.Add((PolicyRuleIds.RefundOwnership, "The credit customer is not the verified customer."));
    }

    private static void EvaluateCredit(JsonElement args, PolicyContext context, List<string> evaluatedRules,
        List<(string RuleId, string Reason)> blocks)
    {
        evaluatedRules.Add(PolicyRuleIds.RefundOwnership);
        evaluatedRules.Add(PolicyRuleIds.CreditCap);

        EvaluateCreditOwnership(args, context, blocks);

        if (GetDecimal(args, "amount") is { } amount && amount > context.Settings.CreditMaxAmount)
            blocks.Add((PolicyRuleIds.CreditCap,
                $"Credit amount {Format(amount)} exceeds the tenant cap {Format(context.Settings.CreditMaxAmount)}."));
    }

    private static void EvaluateSubscriptionOwnership(JsonElement args, PolicyContext context, List<(string RuleId, string Reason)> blocks)
    {
        var subscriptionId = GetString(args, "subscription_id");
        if (context.Subscription is not { ValueKind: JsonValueKind.Object } subscription)
        {
            blocks.Add((PolicyRuleIds.SubscriptionOwnership, "No subscription was found for the verified customer."));
            return;
        }

        var id = GetString(subscription, "id");
        var owner = GetString(subscription, "customerId");
        var status = GetString(subscription, "status");
        if (!string.Equals(id, subscriptionId, StringComparison.Ordinal))
            blocks.Add((PolicyRuleIds.SubscriptionOwnership, "The requested subscription does not match the verified customer's subscription."));
        else if (string.IsNullOrWhiteSpace(context.VerifiedCustomerId)
                 || !string.Equals(owner, context.VerifiedCustomerId, StringComparison.Ordinal))
            blocks.Add((PolicyRuleIds.SubscriptionOwnership, "The subscription does not belong to the verified customer."));
        else if (!string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
            blocks.Add((PolicyRuleIds.SubscriptionOwnership, $"The subscription status '{status ?? "unknown"}' is not active."));
    }

    private static void EvaluateCancelSubscription(JsonElement args, PolicyContext context, List<string> evaluatedRules,
        List<(string RuleId, string Reason)> blocks)
    {
        evaluatedRules.Add(PolicyRuleIds.SubscriptionOwnership);
        EvaluateSubscriptionOwnership(args, context, blocks);
    }

    private static bool TryAutoSend(PolicyContext context, out string failure)
    {
        var settings = context.Settings;
        if (!settings.AutoSendReplies)
        {
            failure = "the tenant has auto_send_replies off.";
            return false;
        }
        var category = context.ClassificationCategory;
        if (string.IsNullOrWhiteSpace(category)
            || !settings.AutoSendCategories.Contains(category, StringComparer.OrdinalIgnoreCase))
        {
            failure = "the classification category is not in auto_send_categories.";
            return false;
        }
        if (context.ClassificationConfidence < settings.AutoSendConfidenceMin)
        {
            failure = "the classification confidence is below auto_send_confidence_min.";
            return false;
        }
        if (context.PlanHasBlockedOrApprovalRequiredAction)
        {
            failure = "the plan contains a blocked or approval-required action.";
            return false;
        }
        if (context.InjectionFlagged)
        {
            failure = "the classification carries an injection flag.";
            return false;
        }
        failure = string.Empty;
        return true;
    }

    private static bool TryValidateArguments(JsonElement args, ToolDefinition definition, out string error)
    {
        if (args.ValueKind != JsonValueKind.Object)
        {
            error = "Tool arguments must be a JSON object.";
            return false;
        }
        var errors = LlmJsonSchemaValidator.Validate(args.GetRawText(), definition.ArgsSchemaJson);
        if (errors.Count > 0)
        {
            error = string.Join("; ", errors);
            return false;
        }
        error = string.Empty;
        return true;
    }

    private static bool TryGetDefinition(string toolName, out ToolDefinition definition)
    {
        if (!string.IsNullOrWhiteSpace(toolName) && ToolRegistry.TryGet(toolName, out var found))
        {
            definition = found;
            return true;
        }
        definition = null!;
        return false;
    }

    private static JsonElement? FindOrder(IReadOnlyList<JsonElement>? orders, string? orderId)
    {
        if (orders is null || string.IsNullOrWhiteSpace(orderId)) return null;
        foreach (var order in orders)
        {
            if (order.ValueKind == JsonValueKind.Object && string.Equals(GetString(order, "id"), orderId, StringComparison.Ordinal))
                return order;
        }
        return null;
    }

    private static DateTimeOffset? ReadDeliveredAt(JsonElement order)
    {
        var deliveredAt = GetString(order, "delivered_at") ?? GetString(order, "deliveryDate");
        if (string.IsNullOrWhiteSpace(deliveredAt)) return null;
        return DateTimeOffset.TryParse(deliveredAt, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed) ? parsed : null;
    }

    private static string? GetString(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(propertyName, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static decimal? GetDecimal(JsonElement parent, string propertyName)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(propertyName, out var value)) return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) ? number : null;
    }

    private static string Format(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
