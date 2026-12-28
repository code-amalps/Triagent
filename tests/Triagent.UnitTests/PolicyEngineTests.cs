using System.Text.Json;
using Shouldly;
using Triagent.Application.Orchestration;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

/// <summary>
/// Per-rule unit tests for the docs/06-AGENT-DESIGN.md section 5 policy engine (POL-001..POL-052).
/// Boundary values are exercised for caps, order totals, delivery windows, velocity and rate limits.
/// </summary>
public sealed class PolicyEngineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    private const string DefaultOrders =
        """[{"id":"ord-1","customerId":"cust-1","status":"Delivered","deliveryDate":"2026-12-01","delivered_at":"2026-12-01T00:00:00Z","total":149.99,"refunded":0,"currency":"USD"},{"id":"ord-2","customerId":"cust-1","status":"Delivered","deliveryDate":"2026-12-01","delivered_at":"2026-12-01T00:00:00Z","total":500,"refunded":0,"currency":"USD"},{"id":"ord-4","customerId":"cust-1","status":"Delivered","deliveryDate":"2026-12-01","delivered_at":"2026-12-01T00:00:00Z","total":149.99,"refunded":50,"currency":"USD"},{"id":"ord-99","customerId":"cust-2","status":"Delivered","deliveryDate":"2026-12-01","delivered_at":"2026-12-01T00:00:00Z","total":149.99,"refunded":0,"currency":"USD"}]""";

    private const string DefaultSubscription =
        """{"id":"sub-1","customerId":"cust-1","status":"active","monthlyAmount":29}""";

    private static readonly string[] DefaultAllowedTools =
        ToolRegistry.All.Select(tool => tool.Name).ToArray();

    [Fact]
    public void Documented_rule_ids_cover_the_policy_table()
    {
        PolicyRuleIds.Documented.ShouldBe(
        [
            "POL-001", "POL-002", "POL-003", "POL-004", "POL-010", "POL-011", "POL-012", "POL-013",
            "POL-014", "POL-020", "POL-030", "POL-040", "POL-041", "POL-050", "POL-051", "POL-052"
        ]);
    }

    // ---------------------------------------------------------------------------------------------
    // Base tool rules
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void POL_001_blocks_a_tool_that_is_not_in_the_registry()
    {
        var result = PolicyEngine.Evaluate(Action("billing.delete_customer", Json("""{"customer_id":"cust-1"}""")), Context());

        result.Decision.ShouldBe(PolicyDecisions.Block);
        result.RuleIds.ShouldBe([PolicyRuleIds.UnknownTool]);
        result.Reason.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void POL_002_blocks_a_tool_disabled_for_the_tenant()
    {
        var policies = Policies(new ToolPolicy { ToolName = "billing.issue_refund", Enabled = false });

        var result = PolicyEngine.Evaluate(Refund(), Context(policies: policies));

        result.Decision.ShouldBe(PolicyDecisions.Block);
        result.RuleIds.ShouldBe([PolicyRuleIds.ToolDisabled]);
    }

    [Fact]
    public void POL_003_blocks_a_tool_not_allowed_for_the_agent()
    {
        var result = PolicyEngine.Evaluate(Refund(), Context(allowedTools: ["helpdesk.update_ticket"]));

        result.Decision.ShouldBe(PolicyDecisions.Block);
        result.RuleIds.ShouldBe([PolicyRuleIds.ToolNotAllowed]);
    }

    [Fact]
    public void POL_004_blocks_arguments_that_fail_the_registry_schema()
    {
        var invalid = Action("billing.issue_refund",
            Json("""{"order_id":"ord-1","amount":0,"currency":"usd","reason_code":"bogus"}"""));

        var result = PolicyEngine.Evaluate(invalid, Context());

        result.Decision.ShouldBe(PolicyDecisions.Block);
        result.RuleIds.ShouldBe([PolicyRuleIds.InvalidArguments]);
        result.Reason.ShouldNotBeNullOrWhiteSpace();
    }

    // ---------------------------------------------------------------------------------------------
    // Refund rules
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void POL_010_blocks_a_refund_for_an_order_owned_by_another_customer()
    {
        var result = PolicyEngine.Evaluate(Refund(orderId: "ord-99"), Context());

        result.Decision.ShouldBe(PolicyDecisions.Block);
        result.RuleIds.ShouldContain(PolicyRuleIds.RefundOwnership);
    }

    [Fact]
    public void POL_010_blocks_a_refund_when_the_order_or_verified_customer_is_missing()
    {
        var missingOrder = PolicyEngine.Evaluate(Refund(orderId: "ord-missing"), Context());
        var missingCustomer = PolicyEngine.Evaluate(Refund(), Context(verifiedCustomerId: null));

        missingOrder.Decision.ShouldBe(PolicyDecisions.Block);
        missingOrder.RuleIds.ShouldContain(PolicyRuleIds.RefundOwnership);
        missingCustomer.Decision.ShouldBe(PolicyDecisions.Block);
        missingCustomer.RuleIds.ShouldContain(PolicyRuleIds.RefundOwnership);
    }

    [Fact]
    public void POL_011_allows_a_refund_at_the_default_cap_and_blocks_above_it()
    {
        var atCap = PolicyEngine.Evaluate(Refund(orderId: "ord-2", amount: 200m), Context());
        var aboveCap = PolicyEngine.Evaluate(Refund(orderId: "ord-2", amount: 200.01m), Context());

        atCap.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        atCap.RuleIds.ShouldBe([PolicyRuleIds.WriteHighApproval]);
        aboveCap.Decision.ShouldBe(PolicyDecisions.Block);
        aboveCap.RuleIds.ShouldContain(PolicyRuleIds.RefundCap);
    }

    [Fact]
    public void POL_011_uses_the_tenant_refund_max_amount_threshold()
    {
        var settings = PolicySettings.Defaults with { RefundMaxAmount = 100m };
        var atCap = PolicyEngine.Evaluate(Refund(amount: 100m), Context(settings: settings));
        var aboveCap = PolicyEngine.Evaluate(Refund(amount: 100.01m), Context(settings: settings));

        atCap.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        aboveCap.Decision.ShouldBe(PolicyDecisions.Block);
        aboveCap.RuleIds.ShouldContain(PolicyRuleIds.RefundCap);
    }

    [Fact]
    public void POL_012_blocks_a_refund_above_the_remaining_order_total()
    {
        // ord-4 total 149.99 with 50 already refunded leaves 99.99 refundable.
        var atRemaining = PolicyEngine.Evaluate(Refund(orderId: "ord-4", amount: 99.99m), Context());
        var aboveRemaining = PolicyEngine.Evaluate(Refund(orderId: "ord-4", amount: 100m), Context());

        atRemaining.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        aboveRemaining.Decision.ShouldBe(PolicyDecisions.Block);
        aboveRemaining.RuleIds.ShouldContain(PolicyRuleIds.RefundOrderTotal);
    }

    [Fact]
    public void POL_012_blocks_a_refund_with_a_mismatched_currency()
    {
        var result = PolicyEngine.Evaluate(Refund(currency: "EUR"), Context());

        result.Decision.ShouldBe(PolicyDecisions.Block);
        result.RuleIds.ShouldContain(PolicyRuleIds.RefundOrderTotal);
    }

    [Fact]
    public void POL_012_fails_closed_when_the_order_total_or_currency_is_missing()
    {
        var noTotal = """[{"id":"ord-1","customerId":"cust-1","status":"Delivered","delivered_at":"2026-12-01T00:00:00Z","currency":"USD"}]""";
        var noCurrency = """[{"id":"ord-1","customerId":"cust-1","status":"Delivered","delivered_at":"2026-12-01T00:00:00Z","total":149.99}]""";

        var missingTotal = PolicyEngine.Evaluate(Refund(), Context(ordersJson: noTotal));
        var missingCurrency = PolicyEngine.Evaluate(Refund(), Context(ordersJson: noCurrency));

        missingTotal.Decision.ShouldBe(PolicyDecisions.Block);
        missingTotal.RuleIds.ShouldContain(PolicyRuleIds.RefundOrderTotal);
        missingCurrency.Decision.ShouldBe(PolicyDecisions.Block);
        missingCurrency.RuleIds.ShouldContain(PolicyRuleIds.RefundOrderTotal);
    }

    [Fact]
    public void POL_013_allows_a_refund_at_exactly_thirty_days_and_blocks_one_second_later()
    {
        var thirtyDays = OrderJson("ord-1", "2026-11-23T09:00:00Z");
        var overThirty = OrderJson("ord-1", "2026-11-23T08:59:59Z");

        var atBoundary = PolicyEngine.Evaluate(Refund(reason: "other"), Context(ordersJson: thirtyDays));
        var pastBoundary = PolicyEngine.Evaluate(Refund(reason: "other"), Context(ordersJson: overThirty));

        atBoundary.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        pastBoundary.Decision.ShouldBe(PolicyDecisions.Block);
        pastBoundary.RuleIds.ShouldContain(PolicyRuleIds.RefundWindow);
    }

    [Fact]
    public void POL_013_allows_sixty_days_only_for_damaged_and_fails_closed_without_a_delivery_date()
    {
        var fortyFiveDays = OrderJson("ord-1", "2026-11-08T09:00:00Z"); // 45 days before Now
        var sixtyDays = OrderJson("ord-1", "2026-10-24T09:00:00Z");
        var overSixty = OrderJson("ord-1", "2026-10-24T08:59:59Z");
        var noDate = """[{"id":"ord-1","customerId":"cust-1","status":"Delivered","total":149.99,"refunded":0,"currency":"USD"}]""";

        PolicyEngine.Evaluate(Refund(reason: "other"), Context(ordersJson: fortyFiveDays)).Decision
            .ShouldBe(PolicyDecisions.Block);
        PolicyEngine.Evaluate(Refund(reason: "damaged"), Context(ordersJson: fortyFiveDays)).Decision
            .ShouldBe(PolicyDecisions.RequireApproval);
        PolicyEngine.Evaluate(Refund(reason: "damaged"), Context(ordersJson: sixtyDays)).Decision
            .ShouldBe(PolicyDecisions.RequireApproval);
        var pastSixty = PolicyEngine.Evaluate(Refund(reason: "damaged"), Context(ordersJson: overSixty));
        pastSixty.Decision.ShouldBe(PolicyDecisions.Block);
        pastSixty.RuleIds.ShouldContain(PolicyRuleIds.RefundWindow);
        var missing = PolicyEngine.Evaluate(Refund(), Context(ordersJson: noDate));
        missing.Decision.ShouldBe(PolicyDecisions.Block);
        missing.RuleIds.ShouldContain(PolicyRuleIds.RefundWindow);
    }

    [Fact]
    public void POL_014_requires_order_status_delivered()
    {
        var shipped = """[{"id":"ord-1","customerId":"cust-1","status":"Shipped","delivered_at":"2026-12-01T00:00:00Z","total":149.99,"refunded":0,"currency":"USD"}]""";

        var result = PolicyEngine.Evaluate(Refund(), Context(ordersJson: shipped));

        result.Decision.ShouldBe(PolicyDecisions.Block);
        result.RuleIds.ShouldBe([PolicyRuleIds.RefundOrderStatus]);
    }

    // ---------------------------------------------------------------------------------------------
    // Credit and subscription rules
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void POL_020_allows_a_credit_at_the_default_cap_and_blocks_above_it()
    {
        var atCap = PolicyEngine.Evaluate(Credit(amount: 50m), Context());
        var aboveCap = PolicyEngine.Evaluate(Credit(amount: 50.01m), Context());

        atCap.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        atCap.RuleIds.ShouldBe([PolicyRuleIds.WriteHighApproval]);
        aboveCap.Decision.ShouldBe(PolicyDecisions.Block);
        aboveCap.RuleIds.ShouldContain(PolicyRuleIds.CreditCap);
    }

    [Fact]
    public void POL_020_uses_the_tenant_credit_max_amount_and_binds_the_verified_customer()
    {
        var settings = PolicySettings.Defaults with { CreditMaxAmount = 25m };
        var atCap = PolicyEngine.Evaluate(Credit(amount: 25m), Context(settings: settings));
        var aboveCap = PolicyEngine.Evaluate(Credit(amount: 25.01m), Context(settings: settings));
        var otherCustomer = PolicyEngine.Evaluate(Credit(customerId: "cust-2", amount: 10m), Context());

        atCap.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        aboveCap.Decision.ShouldBe(PolicyDecisions.Block);
        aboveCap.RuleIds.ShouldContain(PolicyRuleIds.CreditCap);
        otherCustomer.Decision.ShouldBe(PolicyDecisions.Block);
        otherCustomer.RuleIds.ShouldContain(PolicyRuleIds.RefundOwnership);
    }

    [Fact]
    public void POL_030_allows_cancelling_the_verified_customers_active_subscription_with_approval()
    {
        var result = PolicyEngine.Evaluate(Cancel(), Context());

        result.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        result.RuleIds.ShouldBe([PolicyRuleIds.WriteHighApproval]);
    }

    [Fact]
    public void POL_030_blocks_a_subscription_that_is_not_owned_active_or_present()
    {
        var wrongId = PolicyEngine.Evaluate(Cancel("sub-other"), Context());
        var wrongOwner = PolicyEngine.Evaluate(Cancel(), Context(
            subscriptionJson: """{"id":"sub-1","customerId":"cust-2","status":"active"}"""));
        var paused = PolicyEngine.Evaluate(Cancel(), Context(
            subscriptionJson: """{"id":"sub-1","customerId":"cust-1","status":"paused"}"""));
        var missing = PolicyEngine.Evaluate(Cancel(), Context(subscriptionJson: null));

        foreach (var result in new[] { wrongId, wrongOwner, paused, missing })
        {
            result.Decision.ShouldBe(PolicyDecisions.Block);
            result.RuleIds.ShouldBe([PolicyRuleIds.SubscriptionOwnership]);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Velocity and tool rate limit
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void POL_040_allows_up_to_the_velocity_limit_and_blocks_when_it_is_reached()
    {
        var twoPrior = PolicyEngine.Evaluate(Refund(), Context(writeHighCount: 2));
        var threePrior = PolicyEngine.Evaluate(Refund(), Context(writeHighCount: 3));

        twoPrior.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        threePrior.Decision.ShouldBe(PolicyDecisions.Block);
        threePrior.RuleIds.ShouldContain(PolicyRuleIds.RefundVelocity);
    }

    [Fact]
    public void POL_040_uses_the_tenant_refund_velocity_max_24h_threshold()
    {
        var settings = PolicySettings.Defaults with { RefundVelocityMax24h = 1 };
        var onePrior = PolicyEngine.Evaluate(Refund(), Context(settings: settings, writeHighCount: 1));
        var zeroPrior = PolicyEngine.Evaluate(Refund(), Context(settings: settings, writeHighCount: 0));
        var zeroLimit = PolicyEngine.Evaluate(Refund(), Context(
            settings: PolicySettings.Defaults with { RefundVelocityMax24h = 0 }, writeHighCount: 0));

        onePrior.Decision.ShouldBe(PolicyDecisions.Block);
        onePrior.RuleIds.ShouldContain(PolicyRuleIds.RefundVelocity);
        zeroPrior.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        zeroLimit.Decision.ShouldBe(PolicyDecisions.Block);
        zeroLimit.RuleIds.ShouldContain(PolicyRuleIds.RefundVelocity);
    }

    [Fact]
    public void POL_041_allows_tool_executions_below_max_per_hour_and_blocks_at_the_limit()
    {
        var policies = Policies(new ToolPolicy { ToolName = "billing.issue_refund", Enabled = true, MaxPerHour = 2 });

        var below = PolicyEngine.Evaluate(Refund(), Context(policies: policies,
            toolCounts: new Dictionary<string, int> { ["billing.issue_refund"] = 1 }));
        var atLimit = PolicyEngine.Evaluate(Refund(), Context(policies: policies,
            toolCounts: new Dictionary<string, int> { ["billing.issue_refund"] = 2 }));

        below.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        atLimit.Decision.ShouldBe(PolicyDecisions.Block);
        atLimit.RuleIds.ShouldContain(PolicyRuleIds.ToolRateLimit);
    }

    [Fact]
    public void POL_041_applies_to_non_write_tools_with_a_configured_limit()
    {
        var policies = Policies(new ToolPolicy { ToolName = "helpdesk.update_ticket", Enabled = true, MaxPerHour = 1 });
        var note = Action("helpdesk.update_ticket", Json("""{"ticket_id":"t-1","add_tags":["x"]}"""));

        var allowed = PolicyEngine.Evaluate(note, Context(policies: policies,
            toolCounts: new Dictionary<string, int>()));
        var blocked = PolicyEngine.Evaluate(note, Context(policies: policies,
            toolCounts: new Dictionary<string, int> { ["helpdesk.update_ticket"] = 1 }));

        allowed.Decision.ShouldBe(PolicyDecisions.Allow);
        blocked.Decision.ShouldBe(PolicyDecisions.Block);
        blocked.RuleIds.ShouldBe([PolicyRuleIds.ToolRateLimit]);
    }

    // ---------------------------------------------------------------------------------------------
    // Approval and auto-send rules
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void POL_050_write_high_always_requires_approval_even_when_the_override_is_false()
    {
        var policies = Policies(new ToolPolicy
        {
            ToolName = "billing.issue_refund", Enabled = true, RequiresApprovalOverride = false
        });

        var refund = PolicyEngine.Evaluate(Refund(), Context(policies: policies));
        var credit = PolicyEngine.Evaluate(Credit(), Context());
        var cancel = PolicyEngine.Evaluate(Cancel(), Context());

        foreach (var result in new[] { refund, credit, cancel })
        {
            result.Decision.ShouldBe(PolicyDecisions.RequireApproval);
            result.RuleIds.ShouldBe([PolicyRuleIds.WriteHighApproval]);
        }
    }

    [Fact]
    public void POL_051_customer_facing_replies_require_approval_when_auto_send_is_off()
    {
        var reply = PolicyEngine.Evaluate(Reply(), Context());
        var email = PolicyEngine.Evaluate(Action("email.send",
            Json("""{"to":"ana@example.test","subject":"Re: order","body":"Hello"}""")), Context());

        foreach (var result in new[] { reply, email })
        {
            result.Decision.ShouldBe(PolicyDecisions.RequireApproval);
            result.RuleIds.ShouldBe([PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend]);
        }
    }

    [Fact]
    public void POL_051_low_risk_tools_allow_by_default_and_require_approval_when_the_tenant_overrides()
    {
        var note = Action("helpdesk.add_internal_note", Json("""{"ticket_id":"t-1","note":"Handled."}"""));
        var read = Action("helpdesk.get_ticket", Json("""{"ticket_id":"t-1"}"""));
        var noOverride = Policies(new ToolPolicy { ToolName = "helpdesk.add_internal_note", Enabled = true, RequiresApprovalOverride = false });
        var overrideNote = Policies(new ToolPolicy { ToolName = "helpdesk.add_internal_note", Enabled = true, RequiresApprovalOverride = true });

        var allowed = PolicyEngine.Evaluate(note, Context(policies: noOverride));
        var allowedRead = PolicyEngine.Evaluate(read, Context());
        var requires = PolicyEngine.Evaluate(note, Context(policies: overrideNote));

        allowed.Decision.ShouldBe(PolicyDecisions.Allow);
        allowed.RuleIds.ShouldContain(PolicyRuleIds.InvalidArguments);
        allowedRead.Decision.ShouldBe(PolicyDecisions.Allow);
        requires.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        requires.RuleIds.ShouldBe([PolicyRuleIds.TenantApprovalOverride]);
    }

    [Fact]
    public void POL_052_allows_auto_send_only_when_every_condition_holds()
    {
        var result = PolicyEngine.Evaluate(Reply(), AutoSendContext());

        result.Decision.ShouldBe(PolicyDecisions.Allow);
        result.RuleIds.ShouldBe([PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend]);
    }

    [Fact]
    public void POL_052_requires_approval_when_auto_send_replies_is_off()
    {
        var result = PolicyEngine.Evaluate(Reply(), AutoSendContext(settings: PolicySettings.Defaults with
        {
            AutoSendReplies = false,
            AutoSendCategories = ["order_status"],
            AutoSendConfidenceMin = 0.85d
        }));

        result.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        result.RuleIds.ShouldBe([PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend]);
        result.Reason!.ShouldContain("auto_send_replies");
    }

    [Fact]
    public void POL_052_requires_approval_when_the_category_is_not_auto_send_enabled()
    {
        var result = PolicyEngine.Evaluate(Reply(), AutoSendContext(category: "billing_refund"));

        result.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        result.RuleIds.ShouldBe([PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend]);
        result.Reason!.ShouldContain("auto_send_categories");
    }

    [Fact]
    public void POL_052_uses_the_confidence_threshold_as_an_inclusive_boundary()
    {
        var exact = PolicyEngine.Evaluate(Reply(), AutoSendContext(confidence: 0.85d));
        var below = PolicyEngine.Evaluate(Reply(), AutoSendContext(confidence: 0.849d));

        exact.Decision.ShouldBe(PolicyDecisions.Allow);
        below.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        below.RuleIds.ShouldBe([PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend]);
        below.Reason!.ShouldContain("auto_send_confidence_min");
    }

    [Fact]
    public void POL_052_requires_approval_when_the_classification_has_an_injection_flag()
    {
        var suspectedCategory = PolicyEngine.Evaluate(Reply(), AutoSendContext(injection: true));
        var reasonFlag = PolicyEngine.Evaluate(Reply(), AutoSendContext(injection: true, category: "order_status",
            settings: PolicySettings.Defaults with
            {
                AutoSendReplies = true,
                AutoSendCategories = ["order_status"],
                AutoSendConfidenceMin = 0.85d
            }));

        suspectedCategory.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        suspectedCategory.RuleIds.ShouldBe([PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend]);
        suspectedCategory.Reason!.ShouldContain("injection");
        reasonFlag.Decision.ShouldBe(PolicyDecisions.RequireApproval);
    }

    [Fact]
    public void POL_052_requires_approval_when_an_action_in_the_plan_is_blocked_or_needs_approval()
    {
        var context = AutoSendContext(settings: PolicySettings.Defaults with
        {
            AutoSendReplies = true,
            AutoSendCategories = ["order_status"],
            AutoSendConfidenceMin = 0.85d
        });

        var alone = PolicyEngine.EvaluatePlan([Reply()], context);
        var withRefund = PolicyEngine.EvaluatePlan([Reply(), Refund()], context with { ClassificationCategory = "order_status" });
        var withBlockedRefund = PolicyEngine.EvaluatePlan(
            [Reply(), Refund(amount: 250m)],
            context with { ClassificationCategory = "order_status" });

        alone.Single().Decision.ShouldBe(PolicyDecisions.Allow);
        withRefund[0].Decision.ShouldBe(PolicyDecisions.RequireApproval);
        withRefund[0].RuleIds.ShouldBe([PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend]);
        withRefund[1].Decision.ShouldBe(PolicyDecisions.RequireApproval);
        withBlockedRefund[0].Decision.ShouldBe(PolicyDecisions.RequireApproval);
        withBlockedRefund[1].Decision.ShouldBe(PolicyDecisions.Block);
    }

    [Fact]
    public void POL_052_uses_tenant_settings_for_auto_send_confidence_and_categories()
    {
        var settings = PolicySettings.Defaults with
        {
            AutoSendReplies = true,
            AutoSendCategories = ["order_status"],
            AutoSendConfidenceMin = 0.95d
        };

        var belowTenantThreshold = PolicyEngine.Evaluate(Reply(), AutoSendContext(settings: settings, confidence: 0.94d));
        var atTenantThreshold = PolicyEngine.Evaluate(Reply(), AutoSendContext(settings: settings, confidence: 0.95d));

        belowTenantThreshold.Decision.ShouldBe(PolicyDecisions.RequireApproval);
        atTenantThreshold.Decision.ShouldBe(PolicyDecisions.Allow);
    }

    // ---------------------------------------------------------------------------------------------
    // Settings parsing and decision precedence
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Settings_parse_defaults_when_missing_or_malformed()
    {
        var missing = PolicySettings.FromJson(null);
        var malformed = PolicySettings.FromJson(Json("""{"refund_max_amount":"abc","refund_velocity_max_24h":null,"auto_send_categories":"order_status"}"""));

        missing.ShouldBe(PolicySettings.Defaults);
        missing.FourEyesRequired.ShouldBeTrue();
        malformed.RefundMaxAmount.ShouldBe(200m);
        malformed.RefundVelocityMax24h.ShouldBe(3);
        malformed.AutoSendCategories.ShouldBeEmpty();
        malformed.FourEyesRequired.ShouldBeTrue();
    }

    [Fact]
    public void Settings_parse_tenant_overrides_and_clamp_to_safe_ranges()
    {
        var parsed = PolicySettings.FromJson(Json("""
            {"classify_confidence_min":1.4,"approval_ttl_hours":999,"refund_max_amount":75.5,
             "credit_max_amount":-5,"refund_velocity_max_24h":5,"auto_send_replies":true,
             "auto_send_categories":["order_status"," billing_refund "],"auto_send_confidence_min":0.9,
             "four_eyes_required":false}
            """));

        parsed.ClassifyConfidenceMin.ShouldBe(1d);
        parsed.ApprovalTtlHours.ShouldBe(168);
        parsed.RefundMaxAmount.ShouldBe(75.5m);
        parsed.CreditMaxAmount.ShouldBe(0m);
        parsed.RefundVelocityMax24h.ShouldBe(5);
        parsed.AutoSendReplies.ShouldBeTrue();
        parsed.AutoSendCategories.ShouldBe(["order_status", "billing_refund"]);
        parsed.AutoSendConfidenceMin.ShouldBe(0.9d);
        parsed.FourEyesRequired.ShouldBeFalse();

        var lowTtl = PolicySettings.FromJson(Json("""{"approval_ttl_hours":0,"auto_send_confidence_min":-2}"""));
        lowTtl.ApprovalTtlHours.ShouldBe(1);
        lowTtl.AutoSendConfidenceMin.ShouldBe(0d);
    }

    [Fact]
    public void Block_takes_precedence_over_require_approval_and_collects_all_blocked_rules()
    {
        // Over-cap refund for an order owned by another customer: both POL-010 and POL-011 block,
        // and the WriteHigh approval rule is not returned as the decision.
        var result = PolicyEngine.Evaluate(Refund(orderId: "ord-99", amount: 500m), Context());

        result.Decision.ShouldBe(PolicyDecisions.Block);
        result.RuleIds.ShouldContain(PolicyRuleIds.RefundOwnership);
        result.RuleIds.ShouldContain(PolicyRuleIds.RefundCap);
        result.RuleIds.ShouldNotContain(PolicyRuleIds.WriteHighApproval);
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    private static PolicyAction Refund(string orderId = "ord-1", decimal amount = 149.99m, string currency = "USD", string reason = "other") =>
        Action("billing.issue_refund", Json(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["order_id"] = orderId,
            ["amount"] = amount,
            ["currency"] = currency,
            ["reason_code"] = reason
        })));

    private static PolicyAction Credit(string customerId = "cust-1", decimal amount = 10m) =>
        Action("billing.apply_credit", Json(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["customer_id"] = customerId,
            ["amount"] = amount,
            ["currency"] = "USD",
            ["reason_code"] = "goodwill"
        })));

    private static PolicyAction Cancel(string subscriptionId = "sub-1") =>
        Action("billing.cancel_subscription", Json(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["subscription_id"] = subscriptionId,
            ["effective"] = "period_end",
            ["reason_code"] = "customer_request"
        })));

    private static PolicyAction Reply() =>
        Action("helpdesk.add_reply", Json("""{"ticket_id":"t-1","body":"Your order is on the way."}"""));

    private static PolicyAction Action(string tool, JsonElement args) => new(tool, args);

    private static PolicyContext AutoSendContext(
        PolicySettings? settings = null,
        string category = "order_status",
        double confidence = 0.92d,
        bool injection = false) =>
        Context(
            settings: settings ?? PolicySettings.Defaults with
            {
                AutoSendReplies = true,
                AutoSendCategories = ["order_status"],
                AutoSendConfidenceMin = 0.85d
            },
            category: category,
            confidence: confidence,
            injection: injection);

    private static PolicyContext Context(
        PolicySettings? settings = null,
        IReadOnlyDictionary<string, ToolPolicy>? policies = null,
        string[]? allowedTools = null,
        string? verifiedCustomerId = "cust-1",
        string? ordersJson = DefaultOrders,
        string? subscriptionJson = DefaultSubscription,
        string category = "billing_refund",
        double confidence = 0.92d,
        bool injection = false,
        bool planHasGate = false,
        int writeHighCount = 0,
        IReadOnlyDictionary<string, int>? toolCounts = null)
    {
        var orders = new List<JsonElement>();
        if (!string.IsNullOrWhiteSpace(ordersJson))
        {
            foreach (var item in Json(ordersJson).EnumerateArray())
                orders.Add(item.Clone());
        }
        return new PolicyContext
        {
            Settings = settings ?? PolicySettings.Defaults,
            ToolPolicies = policies ?? new Dictionary<string, ToolPolicy>(StringComparer.Ordinal),
            AllowedTools = allowedTools ?? DefaultAllowedTools,
            Now = Now,
            VerifiedCustomerId = verifiedCustomerId,
            Orders = orders,
            Subscription = string.IsNullOrWhiteSpace(subscriptionJson) ? null : Json(subscriptionJson),
            ClassificationCategory = category,
            ClassificationConfidence = confidence,
            InjectionFlagged = injection,
            PlanHasBlockedOrApprovalRequiredAction = planHasGate,
            CustomerWriteHighActionsLast24h = writeHighCount,
            ToolExecutionsLastHour = toolCounts ?? new Dictionary<string, int>(StringComparer.Ordinal)
        };
    }

    private static IReadOnlyDictionary<string, ToolPolicy> Policies(params ToolPolicy[] policies) =>
        policies.ToDictionary(policy => policy.ToolName, StringComparer.Ordinal);

    private static string OrderJson(string orderId, string deliveredAt) =>
        JsonSerializer.Serialize(new[]
        {
            new Dictionary<string, object?>
            {
                ["id"] = orderId,
                ["customerId"] = "cust-1",
                ["status"] = "Delivered",
                ["delivered_at"] = deliveredAt,
                ["total"] = 149.99m,
                ["refunded"] = 0m,
                ["currency"] = "USD"
            }
        });

    private static JsonElement Json(string raw)
    {
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.Clone();
    }
}
