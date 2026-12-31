using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Triagent.Application.Auditing;
using Triagent.Application.Connectors;
using Triagent.Application.Orchestration;
using Triagent.Application.Tenancy;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Tools;
using Xunit;

namespace Triagent.UnitTests;

/// <summary>
/// M4-S02 tool gateway tests. Every registered tool is invoked through the gateway pipeline:
/// allowlist -> schema -> tenant -> ownership binding -> policy -> approval proof -> idempotency -> execute -> audit.
/// All fixtures are synthetic.
/// </summary>
public sealed class ToolGatewayTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid OtherTenantId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly string[] AllToolNames = ToolRegistry.All.Select(tool => tool.Name).ToArray();
    private static readonly DateTimeOffset HarnessNow = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Crm_find_customer_reads_the_tenant_scoped_crm_record()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            """{"id":"cust-1","email":"alice@example.test","plan":"gold","status":"active","creditBalance":12.5}"""));

        var result = await harness.Gateway.ExecuteAsync("crm.find_customer", Args("""{"email":"alice@example.test"}"""), Context());

        result.Succeeded.ShouldBeTrue();
        result.Status.ShouldBe(ToolExecutionStatuses.Succeeded);
        result.Tool.ShouldBe("crm.find_customer");
        result.Risk.ShouldBe(ToolRiskLevels.Read);
        result.ErrorCode.ShouldBeNull();
        var output = result.Output!.Value;
        output.GetProperty("id").GetString().ShouldBe("cust-1");
        output.GetProperty("email").GetString().ShouldBe("alice@example.test");
        output.GetProperty("creditBalance").GetDecimal().ShouldBe(12.5m);

        var factoryCall = harness.Factory.Calls.ShouldHaveSingleItem();
        factoryCall.Name.ShouldBe("tool-crm");
        factoryCall.BaseAddress.ToString().ShouldBe("https://crm.example.test/");
        factoryCall.Timeout.ShouldBe(TimeSpan.FromSeconds(10));
        factoryCall.AllowPrivateNetworks.ShouldBeFalse();
        factoryCall.MaxRetries.ShouldBe(2);
        var connector = harness.Factory.LastConnector!;
        connector.Disposed.ShouldBeTrue();
        var request = connector.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Get);
        request.Path.ShouldBe("api/acme-retail/crm/customers/by-email/alice%40example.test");
        request.Headers.ShouldBeNull();

        var audit = harness.Audit.Entries.ShouldHaveSingleItem();
        audit.Action.ShouldBe("tool.executed");
        audit.EntityType.ShouldBe("tool");
        audit.EntityId.ShouldBe("crm.find_customer");
        audit.CorrelationId.ShouldBe("corr-tool-test");
        audit.ActorType.ShouldBe(AuditActorType.System);
        audit.Reason.ShouldBeNull();
        var summary = SummaryOf(audit);
        summary.GetProperty("tool").GetString().ShouldBe("crm.find_customer");
        summary.GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.Succeeded);
        summary.GetProperty("errorCode").ValueKind.ShouldBe(JsonValueKind.Null);
        summary.GetProperty("phase").GetString().ShouldBe("test");
        summary.GetProperty("risk").GetString().ShouldBe(ToolRiskLevels.Read);
        summary.GetProperty("customerId").ValueKind.ShouldBe(JsonValueKind.Null);
        summary.GetProperty("ruleIds").GetArrayLength().ShouldBe(0);
        summary.GetProperty("idempotentReplay").GetBoolean().ShouldBeFalse();
        (await harness.Db.IdempotencyRecords.ToListAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Crm_find_customer_returns_not_found_for_unknown_email()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        var result = await harness.Gateway.ExecuteAsync("crm.find_customer", Args("""{"email":"missing@example.test"}"""), Context());

        result.Status.ShouldBe(ToolExecutionStatuses.NotFound);
        result.ErrorCode.ShouldBe(ToolErrorCodes.NotFound);
        result.Output.ShouldBeNull();
        result.Succeeded.ShouldBeFalse();
        harness.Factory.LastConnector!.Disposed.ShouldBeTrue();
        SummaryOf(harness.Audit.Entries.ShouldHaveSingleItem()).GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.NotFound);
    }

    [Fact]
    public async Task Billing_read_tools_quote_limits_and_select_the_active_subscription()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("billing")]);
        harness.Factory.Responder = (request, _) => Task.FromResult(request.RelativePath.Contains("orders", StringComparison.Ordinal)
            ? JsonResponse("""[{"id":"order-1","customerId":"cust-1","productId":"sku-1","status":"Delivered","deliveryDate":"2026-12-01","total":149.99,"refunded":0}]""")
            : JsonResponse("""[{"id":"sub-old","customerId":"cust-1","status":"cancelled","monthlyAmount":19,"renewalDate":"2027-01-01"},{"id":"sub-active","customerId":"cust-1","status":"active","monthlyAmount":29,"renewalDate":"2027-01-01"}]"""));

        var orders = await harness.Gateway.ExecuteAsync("billing.get_orders", Args("""{"customer_id":"cust-1","limit":3}"""), Context());
        var subscription = await harness.Gateway.ExecuteAsync("billing.get_subscription", Args("""{"customer_id":"cust-1"}"""), Context());

        orders.Succeeded.ShouldBeTrue();
        orders.Output!.Value.GetArrayLength().ShouldBe(1);
        orders.Output!.Value[0].GetProperty("id").GetString().ShouldBe("order-1");
        subscription.Succeeded.ShouldBeTrue();
        subscription.Output!.Value.GetProperty("id").GetString().ShouldBe("sub-active");
        harness.Factory.Calls.Count.ShouldBe(2);
        harness.Factory.Calls.ShouldAllBe(call => call.Name == "tool-billing");
        var requests = harness.Factory.LastConnector!.Requests;
        requests[0].Path.ShouldBe("api/acme-retail/billing/subscriptions?customerId=cust-1");
    }

    [Fact]
    public async Task Billing_get_orders_forwards_the_customer_and_limit_to_the_connector()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("billing")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse("[]"));

        var result = await harness.Gateway.ExecuteAsync("billing.get_orders", Args("""{"customer_id":"cust-1","limit":3}"""), Context());

        result.Succeeded.ShouldBeTrue();
        result.Output!.Value.GetArrayLength().ShouldBe(0);
        var request = harness.Factory.LastConnector!.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Get);
        request.Path.ShouldBe("api/acme-retail/billing/orders?customerId=cust-1&limit=3");
    }

    [Fact]
    public async Task Helpdesk_get_ticket_reads_the_tenant_scoped_ticket()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            """{"id":"ticket-1","externalId":"EXT-1","customerEmail":"alice@example.test","subject":"Where is my order?","status":"New","priority":"Normal","tags":["delivery"],"notes":[],"replies":[]}"""));

        var result = await harness.Gateway.ExecuteAsync("helpdesk.get_ticket", Args("""{"ticket_id":"ticket-1"}"""), Context());

        result.Succeeded.ShouldBeTrue();
        result.Output!.Value.GetProperty("subject").GetString().ShouldBe("Where is my order?");
        harness.Factory.LastConnector!.Requests.ShouldHaveSingleItem().Path.ShouldBe("api/acme-retail/helpdesk/tickets/ticket-1");
    }

    [Fact]
    public async Task Write_low_tools_are_executed_through_the_helpdesk_connector_with_idempotency_keys()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            """{"id":"ticket-1","externalId":"EXT-1","customerEmail":"alice@example.test","subject":"Where is my order?","status":"Triaging","priority":"High","tags":["billing"],"notes":["Checked order."],"replies":[]}"""));
        var noteArgs = Args("""{"ticket_id":"ticket-1","note":"Checked order."}""");
        var updateArgs = Args("""{"ticket_id":"ticket-1","status":"Triaging","priority":"High","add_tags":["billing"]}""");
        var noteContext = Context(stepSeq: 4, phase: "tool_call");
        var updateContext = Context(stepSeq: 5, phase: "tool_call");

        var note = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", noteArgs, noteContext);
        var noteConnector = harness.Factory.LastConnector!;
        var update = await harness.Gateway.ExecuteAsync("helpdesk.update_ticket", updateArgs, updateContext);
        var updateConnector = harness.Factory.LastConnector!;

        note.Succeeded.ShouldBeTrue();
        note.Risk.ShouldBe(ToolRiskLevels.WriteLow);
        update.Succeeded.ShouldBeTrue();
        update.Risk.ShouldBe(ToolRiskLevels.WriteLow);
        update.Output!.Value.GetProperty("status").GetString().ShouldBe("Triaging");
        harness.Factory.Calls.Count.ShouldBe(2);
        noteConnector.Disposed.ShouldBeTrue();
        updateConnector.Disposed.ShouldBeTrue();
        var noteRequest = noteConnector.Requests.ShouldHaveSingleItem();
        noteRequest.Method.ShouldBe(HttpMethod.Post);
        noteRequest.Path.ShouldBe("api/acme-retail/helpdesk/tickets/ticket-1/notes");
        var noteKey = ToolGateway.ComputeIdempotencyKey(TenantId, noteContext.ExecutionId!.Value, 4, "helpdesk.add_internal_note",
            ApprovalArgsHash.Compute("helpdesk.add_internal_note", noteArgs));
        noteRequest.Headers!["Idempotency-Key"].ShouldBe(noteKey);
        using (var body = JsonDocument.Parse(noteRequest.Body!)) body.RootElement.GetProperty("body").GetString().ShouldBe("Checked order.");
        var updateRequest = updateConnector.Requests.ShouldHaveSingleItem();
        updateRequest.Method.ShouldBe(HttpMethod.Put);
        updateRequest.Path.ShouldBe("api/acme-retail/helpdesk/tickets/ticket-1");
        var updateKey = ToolGateway.ComputeIdempotencyKey(TenantId, updateContext.ExecutionId!.Value, 5, "helpdesk.update_ticket",
            ApprovalArgsHash.Compute("helpdesk.update_ticket", updateArgs));
        updateRequest.Headers!["Idempotency-Key"].ShouldBe(updateKey);
        using (var body = JsonDocument.Parse(updateRequest.Body!))
        {
            body.RootElement.GetProperty("status").GetString().ShouldBe("Triaging");
            body.RootElement.GetProperty("priority").GetString().ShouldBe("High");
            body.RootElement.GetProperty("addTags").EnumerateArray().Select(item => item.GetString()).ShouldBe(["billing"]);
        }

        var records = await harness.Db.IdempotencyRecords.AsNoTracking().OrderBy(row => row.CreatedAt).ToListAsync();
        records.Count.ShouldBe(2);
        records.ShouldAllBe(row => row.Status == ToolIdempotencyStatuses.Succeeded && row.Response != null && row.CompletedAt != null);
        records.Select(row => row.Key).ShouldBe([noteKey, updateKey]);
    }

    [Theory]
    [InlineData("helpdesk.add_reply", """{"ticket_id":"ticket-1","body":"Hello from support."}""")]
    [InlineData("email.send", """{"to":"alice@example.test","subject":"Re: your request","body":"Hello from support."}""")]
    [InlineData("billing.issue_refund", """{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}""")]
    [InlineData("billing.apply_credit", """{"customer_id":"cust-1","amount":42.5,"currency":"USD","reason_code":"goodwill"}""")]
    [InlineData("billing.cancel_subscription", """{"subscription_id":"sub-1","effective":"now","reason_code":"customer_request"}""")]
    public async Task Write_medium_and_high_tools_require_an_approval_proof_before_idempotency_or_connectors(string toolName, string argsJson)
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk"), Connector("email"), Connector("billing")]);
        var expectedRules = toolName == "billing.issue_refund" || toolName.StartsWith("billing.", StringComparison.Ordinal)
            ? new[] { PolicyRuleIds.WriteHighApproval }
            : new[] { PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend };

        var result = await harness.Gateway.ExecuteAsync(toolName, Args(argsJson), Context(policy: VerifiedCustomerPolicy()));

        result.Status.ShouldBe(ToolExecutionStatuses.ApprovalRequired);
        result.ErrorCode.ShouldBe(ToolErrorCodes.ApprovalRequired);
        result.Succeeded.ShouldBeFalse();
        result.Output.ShouldBeNull();
        result.RuleIds.ShouldBe(expectedRules);
        new[] { ToolRiskLevels.WriteMedium, ToolRiskLevels.WriteHigh }.ShouldContain(result.Risk);
        harness.Factory.Calls.ShouldBeEmpty();
        (await harness.Db.IdempotencyRecords.ToListAsync()).ShouldBeEmpty();
        var summary = SummaryOf(harness.Audit.Entries.ShouldHaveSingleItem());
        summary.GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.ApprovalRequired);
        summary.GetProperty("errorCode").GetString().ShouldBe(ToolErrorCodes.ApprovalRequired);
        summary.GetProperty("ruleIds").EnumerateArray().Select(rule => rule.GetString()).ShouldBe(expectedRules);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("crm.delete_customer")]
    [InlineData("KB.SEARCH")]
    public async Task Unregistered_tools_are_rejected_with_pol_001_and_audited(string toolName)
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")]);

        var result = await harness.Gateway.ExecuteAsync(toolName, Args("{}"), Context());

        result.Status.ShouldBe(ToolExecutionStatuses.UnknownTool);
        result.ErrorCode.ShouldBe(ToolErrorCodes.UnknownTool);
        result.Risk.ShouldBe(ToolRiskLevels.Unknown);
        result.Tool.ShouldBe(toolName);
        result.RuleIds!.ShouldContain(PolicyRuleIds.UnknownTool);
        harness.Factory.Calls.ShouldBeEmpty();
        var audit = harness.Audit.Entries.ShouldHaveSingleItem();
        audit.Action.ShouldBe("tool.executed");
        audit.EntityId.ShouldBe("unknown");
        SummaryOf(audit).GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.UnknownTool);
        SummaryOf(audit).GetProperty("ruleIds").EnumerateArray().Select(rule => rule.GetString()).ShouldContain(PolicyRuleIds.UnknownTool);
    }

    [Fact]
    public async Task Blank_tool_name_is_rejected()
    {
        await using var harness = await Harness.CreateAsync();

        var result = await harness.Gateway.ExecuteAsync("   ", Args("{}"), Context());

        result.Status.ShouldBe(ToolExecutionStatuses.UnknownTool);
        result.ErrorCode.ShouldBe(ToolErrorCodes.UnknownTool);
    }

    [Fact]
    public async Task Tool_outside_the_effective_allowlist_is_blocked_with_pol_003_before_any_connector_call()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")]);

        var result = await harness.Gateway.ExecuteAsync("crm.find_customer", Args("""{"email":"alice@example.test"}"""),
            Context(allowedTools: ["kb.search"]));

        result.Status.ShouldBe(ToolExecutionStatuses.Blocked);
        result.ErrorCode.ShouldBe(ToolErrorCodes.PolicyBlocked);
        result.RuleIds!.ShouldBe(new[] { PolicyRuleIds.ToolNotAllowed });
        harness.Factory.Calls.ShouldBeEmpty();
        (await harness.Db.IdempotencyRecords.ToListAsync()).ShouldBeEmpty();
        var summary = SummaryOf(harness.Audit.Entries.ShouldHaveSingleItem());
        summary.GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.Blocked);
        summary.GetProperty("errorCode").GetString().ShouldBe(ToolErrorCodes.PolicyBlocked);
        summary.GetProperty("ruleIds").EnumerateArray().Select(rule => rule.GetString()).ShouldBe(new[] { PolicyRuleIds.ToolNotAllowed });
    }

    [Fact]
    public async Task Tool_disabled_by_the_tenant_policy_is_blocked_with_pol_002()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")],
            policies: [ToolPolicyRow("crm.find_customer", enabled: false)]);

        var result = await harness.Gateway.ExecuteAsync("crm.find_customer", Args("""{"email":"alice@example.test"}"""), Context());

        result.Status.ShouldBe(ToolExecutionStatuses.Blocked);
        result.ErrorCode.ShouldBe(ToolErrorCodes.PolicyBlocked);
        result.RuleIds!.ShouldBe(new[] { PolicyRuleIds.ToolDisabled });
        harness.Factory.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Policy_blocks_over_cap_refund_with_rule_id_even_when_caller_supplies_looser_thresholds()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("billing")]);
        var args = Args("""{"order_id":"ord-1","amount":250,"currency":"USD","reason_code":"damaged"}""");
        var executionId = Guid.NewGuid();
        var loosePolicy = VerifiedCustomerPolicy() with
        {
            Settings = new PolicySettings { RefundMaxAmount = 100000m }
        };
        var context = Context(policy: loosePolicy, executionId: executionId, stepSeq: 4,
            approval: ProofFor("billing.issue_refund", args, executionId), phase: "tool_call");

        var result = await harness.Gateway.ExecuteAsync("billing.issue_refund", args, context);

        result.Status.ShouldBe(ToolExecutionStatuses.Blocked);
        result.ErrorCode.ShouldBe(ToolErrorCodes.PolicyBlocked);
        result.RuleIds!.ShouldContain(PolicyRuleIds.RefundCap);
        result.RuleIds!.ShouldNotContain(PolicyRuleIds.WriteHighApproval);
        result.Succeeded.ShouldBeFalse();
        harness.Factory.Calls.ShouldBeEmpty();
        (await harness.Db.IdempotencyRecords.ToListAsync()).ShouldBeEmpty();
        var audit = harness.Audit.Entries.ShouldHaveSingleItem();
        audit.Reason.ShouldBe(ToolErrorCodes.PolicyBlocked);
        var summary = SummaryOf(audit);
        summary.GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.Blocked);
        summary.GetProperty("ruleIds").EnumerateArray().Select(rule => rule.GetString()).ShouldContain(PolicyRuleIds.RefundCap);
        summary.GetProperty("approvalId").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Write_low_tool_requires_approval_when_tenant_policy_sets_the_override()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")],
            policies: [ToolPolicyRow("helpdesk.add_internal_note", requiresApprovalOverride: true)]);
        var args = Args("""{"ticket_id":"ticket-1","note":"Checked."}""");

        var result = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args,
            Context(stepSeq: 5, phase: "tool_call"));

        result.Status.ShouldBe(ToolExecutionStatuses.ApprovalRequired);
        result.ErrorCode.ShouldBe(ToolErrorCodes.ApprovalRequired);
        result.RuleIds!.ShouldBe(new[] { PolicyRuleIds.TenantApprovalOverride });
        harness.Factory.Calls.ShouldBeEmpty();
        (await harness.Db.IdempotencyRecords.ToListAsync()).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("billing.issue_refund", """{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}""", "no-orders", PolicyRuleIds.RefundOwnership)]
    [InlineData("billing.issue_refund", """{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}""", "foreign-order", PolicyRuleIds.RefundOwnership)]
    [InlineData("billing.apply_credit", """{"customer_id":"cust-2","amount":42.5,"currency":"USD","reason_code":"goodwill"}""", "verified", PolicyRuleIds.RefundOwnership)]
    [InlineData("billing.apply_credit", """{"customer_id":"cust-1","amount":42.5,"currency":"USD","reason_code":"goodwill"}""", "no-customer", PolicyRuleIds.RefundOwnership)]
    [InlineData("billing.cancel_subscription", """{"subscription_id":"sub-1","effective":"now","reason_code":"customer_request"}""", "no-subscription", PolicyRuleIds.SubscriptionOwnership)]
    [InlineData("billing.cancel_subscription", """{"subscription_id":"sub-other","effective":"now","reason_code":"customer_request"}""", "verified", PolicyRuleIds.SubscriptionOwnership)]
    public async Task Ownership_binding_blocks_write_high_targets_that_are_not_bound_to_the_verified_customer(
        string toolName, string argsJson, string policyKind, string expectedRule)
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("billing")]);
        var args = Args(argsJson);
        var executionId = Guid.NewGuid();
        var policy = policyKind switch
        {
            "no-orders" => new PolicyContext { VerifiedCustomerId = "cust-1" },
            "no-customer" => new PolicyContext { VerifiedCustomerId = null },
            "no-subscription" => VerifiedCustomerPolicy(includeSubscription: false),
            "foreign-order" => VerifiedCustomerPolicy(orderCustomerId: "cust-2"),
            _ => VerifiedCustomerPolicy()
        };
        var context = Context(policy: policy, executionId: executionId, stepSeq: 4,
            approval: ProofFor(toolName, args, executionId), phase: "tool_call");

        var result = await harness.Gateway.ExecuteAsync(toolName, args, context);

        result.Status.ShouldBe(ToolExecutionStatuses.Blocked);
        result.ErrorCode.ShouldBe(ToolErrorCodes.PolicyBlocked);
        result.RuleIds!.ShouldContain(expectedRule);
        result.Succeeded.ShouldBeFalse();
        harness.Factory.Calls.ShouldBeEmpty();
        (await harness.Db.IdempotencyRecords.ToListAsync()).ShouldBeEmpty();
        SummaryOf(harness.Audit.Entries.ShouldHaveSingleItem()).GetProperty("ruleIds").EnumerateArray()
            .Select(rule => rule.GetString()).ShouldContain(expectedRule);
    }

    [Theory]
    [InlineData("crm.find_customer", """{"email":"not-an-email"}""")]
    [InlineData("billing.get_orders", """{"customer_id":"cust-1","limit":11}""")]
    [InlineData("billing.get_subscription", """{"customer_id":""}""")]
    [InlineData("helpdesk.get_ticket", """{"ticket_id":"ticket-1","extra":true}""")]
    [InlineData("kb.search", """{"query":"refund","top_k":6}""")]
    [InlineData("kb.search", """{"query":"   "}""")]
    [InlineData("helpdesk.add_internal_note", """{"ticket_id":"ticket-1"}""")]
    [InlineData("helpdesk.update_ticket", """{"ticket_id":"ticket-1","add_tags":[""]}""")]
    [InlineData("billing.issue_refund", """{"order_id":"ord-1","amount":0,"currency":"usd","reason_code":"damaged"}""")]
    public async Task Invalid_arguments_are_rejected_before_tenant_or_connector_lookup(string toolName, string json)
    {
        await using var harness = await Harness.CreateAsync(hasTenant: false, seedTenant: false);

        var result = await harness.Gateway.ExecuteAsync(toolName, Args(json), Context());

        result.Status.ShouldBe(ToolExecutionStatuses.InvalidArguments);
        result.ErrorCode.ShouldBe(ToolErrorCodes.InvalidArguments);
        result.Error.ShouldNotBeNullOrWhiteSpace();
        result.Output.ShouldBeNull();
        harness.Factory.Calls.ShouldBeEmpty();
        harness.KnowledgeBase.Calls.ShouldBeEmpty();
        SummaryOf(harness.Audit.Entries.ShouldHaveSingleItem()).GetProperty("errorCode").GetString().ShouldBe(ToolErrorCodes.InvalidArguments);
    }

    [Fact]
    public async Task Undefined_tool_arguments_are_rejected_as_invalid()
    {
        await using var harness = await Harness.CreateAsync(hasTenant: false, seedTenant: false);

        var result = await harness.Gateway.ExecuteAsync("crm.find_customer", default, Context());

        result.Status.ShouldBe(ToolExecutionStatuses.InvalidArguments);
        result.ErrorCode.ShouldBe(ToolErrorCodes.InvalidArguments);
        result.Error.ShouldNotBeNull();
        result.Error.ShouldContain("must be provided");
    }

    [Fact]
    public async Task Missing_tenant_context_returns_tenant_required_without_calling_connectors_or_kb()
    {
        await using var harness = await Harness.CreateAsync(hasTenant: false, seedTenant: false, connectors: [Connector("crm")]);

        var connectorResult = await harness.Gateway.ExecuteAsync("crm.find_customer", Args("""{"email":"alice@example.test"}"""), Context());
        var noteResult = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", Args("""{"ticket_id":"ticket-1","note":"Checked."}"""), Context());
        var kbResult = await harness.Gateway.ExecuteAsync("kb.search", Args("""{"query":"refund"}"""), Context());

        connectorResult.Status.ShouldBe(ToolExecutionStatuses.Error);
        connectorResult.ErrorCode.ShouldBe(ToolErrorCodes.TenantRequired);
        noteResult.ErrorCode.ShouldBe(ToolErrorCodes.TenantRequired);
        kbResult.ErrorCode.ShouldBe(ToolErrorCodes.TenantRequired);
        harness.Factory.Calls.ShouldBeEmpty();
        harness.KnowledgeBase.Calls.ShouldBeEmpty();
        harness.Audit.Entries.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Unknown_tenant_row_returns_tenant_required_without_connector_lookup()
    {
        await using var harness = await Harness.CreateAsync(hasTenant: true, tenantId: TenantId, seedTenant: false, connectors: [Connector("crm")]);

        var result = await harness.Gateway.ExecuteAsync("crm.find_customer", Args("""{"email":"alice@example.test"}"""), Context());

        result.Status.ShouldBe(ToolExecutionStatuses.Error);
        result.ErrorCode.ShouldBe(ToolErrorCodes.TenantRequired);
        result.Error.ShouldNotBeNull();
        result.Error.ShouldContain("not valid");
        harness.Factory.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Missing_disabled_invalid_or_foreign_connectors_return_not_configured()
    {
        var args = Args("""{"email":"alice@example.test"}""");

        await using (var missing = await Harness.CreateAsync())
        {
            var result = await missing.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            result.ErrorCode.ShouldBe(ToolErrorCodes.NotConfigured);
            missing.Factory.Calls.ShouldBeEmpty();
        }

        await using (var disabled = await Harness.CreateAsync(connectors: [Connector("crm", enabled: false)]))
        {
            var result = await disabled.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            disabled.Factory.Calls.ShouldBeEmpty();
        }

        await using (var invalidUrl = await Harness.CreateAsync(connectors: [Connector("crm", baseUrl: "not-a-url")]))
        {
            var result = await invalidUrl.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            invalidUrl.Factory.Calls.ShouldBeEmpty();
        }

        await using (var nonHttpUrl = await Harness.CreateAsync(connectors: [Connector("crm", baseUrl: "ftp://crm.example.test")]))
        {
            var result = await nonHttpUrl.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            nonHttpUrl.Factory.Calls.ShouldBeEmpty();
        }

        await using (var userInfoUrl = await Harness.CreateAsync(connectors: [Connector("crm", baseUrl: "https://synthetic-user:synthetic-pass@crm.example.test")]))
        {
            var result = await userInfoUrl.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            userInfoUrl.Factory.Calls.ShouldBeEmpty();
        }

        await using (var foreign = await Harness.CreateAsync(hasTenant: true, tenantId: OtherTenantId, seedTenant: true, connectors: [Connector("crm", tenantId: TenantId)]))
        {
            var result = await foreign.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.Status.ShouldBe(ToolExecutionStatuses.NotConfigured);
            foreign.Factory.Calls.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Connector_failures_are_mapped_to_safe_errors_and_connectors_are_disposed()
    {
        var args = Args("""{"email":"alice@example.test"}""");

        await using (var httpError = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            httpError.Factory.Responder = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var result = await httpError.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.Status.ShouldBe(ToolExecutionStatuses.Error);
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorError);
            result.Error.ShouldBe("Connector returned HTTP 503.");
            httpError.Factory.LastConnector!.Disposed.ShouldBeTrue();
        }

        await using (var networkError = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            networkError.Factory.Responder = (_, _) => throw new HttpRequestException("unreachable");
            var result = await networkError.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.Status.ShouldBe(ToolExecutionStatuses.Error);
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorUnavailable);
            result.Error.ShouldBe("Connector call failed.");
            networkError.Factory.LastConnector!.Disposed.ShouldBeTrue();
        }

        await using (var timeout = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            timeout.Factory.Responder = (_, _) => throw new TimeoutException("slow");
            var result = await timeout.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorUnavailable);
            timeout.Factory.LastConnector!.Disposed.ShouldBeTrue();
        }

        await using (var internalTimeout = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            internalTimeout.Factory.Responder = (_, _) => throw new OperationCanceledException();
            var result = await internalTimeout.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorUnavailable);
            internalTimeout.Factory.LastConnector!.Disposed.ShouldBeTrue();
        }

        await using (var invalidJson = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            invalidJson.Factory.Responder = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("not-json", Encoding.UTF8, "application/json")
            });
            var result = await invalidJson.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorUnavailable);
            invalidJson.Factory.LastConnector!.Disposed.ShouldBeTrue();
        }

        await using (var factoryFailure = await Harness.CreateAsync(connectors: [Connector("crm")]))
        {
            factoryFailure.Factory.CreateException = new TimeoutException("factory timeout");
            var result = await factoryFailure.Gateway.ExecuteAsync("crm.find_customer", args, Context());
            result.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorUnavailable);
            factoryFailure.Factory.LastConnector.ShouldBeNull();
        }
    }

    [Fact]
    public async Task Caller_cancellation_is_propagated_after_disposing_the_connector()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")]);
        using var cancellation = new CancellationTokenSource();
        harness.Factory.Responder = (_, _) =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        };

        await Should.ThrowAsync<OperationCanceledException>(() => harness.Gateway.ExecuteAsync(
            "crm.find_customer", Args("""{"email":"alice@example.test"}"""), Context(), cancellation.Token));

        harness.Factory.LastConnector!.Disposed.ShouldBeTrue();
    }

    [Fact]
    public async Task Knowledge_base_search_uses_the_tenant_scoped_service_and_enforces_top_k()
    {
        await using var harness = await Harness.CreateAsync();
        var hitId = Guid.NewGuid();
        harness.KnowledgeBase.Result =
        [
            new KnowledgeBaseHit(hitId, "Refund policy", "How to handle a refund.", ["billing", "refunds"], DateTimeOffset.Parse("2026-12-22T10:00:00Z"))
        ];

        var defaultResult = await harness.Gateway.ExecuteAsync("kb.search", Args("""{"query":"refund policy"}"""), Context(allowedTools: ["kb.search"]));
        var limitedResult = await harness.Gateway.ExecuteAsync("kb.search", Args("""{"query":"refund policy","top_k":2}"""), Context(allowedTools: ["kb.search"]));

        defaultResult.Succeeded.ShouldBeTrue();
        defaultResult.Risk.ShouldBe(ToolRiskLevels.Read);
        defaultResult.Output!.Value.GetArrayLength().ShouldBe(1);
        defaultResult.Output!.Value[0].GetProperty("id").GetGuid().ShouldBe(hitId);
        defaultResult.Output!.Value[0].GetProperty("title").GetString().ShouldBe("Refund policy");
        limitedResult.Succeeded.ShouldBeTrue();
        harness.KnowledgeBase.Calls.Count.ShouldBe(2);
        harness.KnowledgeBase.Calls[0].ShouldBe(("refund policy", 5));
        harness.KnowledgeBase.Calls[1].ShouldBe(("refund policy", 2));

        harness.KnowledgeBase.Exception = new ArgumentOutOfRangeException("topK", "Top-k is out of range.");
        var invalid = await harness.Gateway.ExecuteAsync("kb.search", Args("""{"query":"refund"}"""), Context(allowedTools: ["kb.search"]));
        invalid.Status.ShouldBe(ToolExecutionStatuses.InvalidArguments);
        invalid.ErrorCode.ShouldBe(ToolErrorCodes.InvalidArguments);
        harness.Audit.Entries.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Connector_configuration_is_forwarded_to_the_factory()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("crm")], allowPrivateNetworks: true);
        harness.Factory.Responder = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        _ = await harness.Gateway.ExecuteAsync("crm.find_customer", Args("""{"email":"alice@example.test"}"""), Context());

        harness.Factory.Calls.ShouldHaveSingleItem().AllowPrivateNetworks.ShouldBeTrue();
    }

    [Fact]
    public void AddTriagentTools_registers_scoped_tool_services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ITenantContext>(new MutableTenantContext(TenantId));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton<IConnectorFactory>(new FakeConnectorFactory());
        services.AddDbContext<TriagentDbContext>(options => options.UseInMemoryDatabase("tools-di"));
        services.RemoveAll<TriagentDbContext>();
        services.AddScoped<TriagentDbContext>(provider => new ToolTestDbContext(
            provider.GetRequiredService<DbContextOptions<TriagentDbContext>>(),
            provider.GetRequiredService<ITenantContext>()));
        services.AddTriagentTools();
        using (var provider = services.BuildServiceProvider())
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IToolGateway>().ShouldBeOfType<ToolGateway>();
            scope.ServiceProvider.GetRequiredService<IToolGateway>().ShouldBeSameAs(scope.ServiceProvider.GetRequiredService<IToolGateway>());
            scope.ServiceProvider.GetRequiredService<IKnowledgeBaseSearch>().ShouldBeOfType<PostgresKnowledgeBaseSearch>();
        }

        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(IToolGateway) && descriptor.Lifetime == ServiceLifetime.Scoped);
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(IKnowledgeBaseSearch) && descriptor.Lifetime == ServiceLifetime.Scoped);
        services.ShouldContain(descriptor => descriptor.ServiceType == typeof(TimeProvider) && descriptor.Lifetime == ServiceLifetime.Singleton);
    }

    [Fact]
    public async Task Write_high_refund_without_an_approval_proof_is_approval_required()
        => await AssertRefundRequiresApprovalAsync((_, _, _) => null);

    [Fact]
    public async Task Write_high_refund_with_pending_or_rejected_proof_is_approval_required()
    {
        await AssertRefundRequiresApprovalAsync((tool, args, executionId) =>
            ProofFor(tool, args, executionId) with { Status = "Pending" });
        await AssertRefundRequiresApprovalAsync((tool, args, executionId) =>
            ProofFor(tool, args, executionId) with { Status = "Rejected" });
    }

    [Fact]
    public async Task Write_high_refund_with_expired_proof_is_approval_required()
    {
        await AssertRefundRequiresApprovalAsync((tool, args, executionId) =>
            ProofFor(tool, args, executionId, expiresAt: HarnessNow.AddSeconds(-1)));
        await AssertRefundRequiresApprovalAsync((tool, args, executionId) =>
            ProofFor(tool, args, executionId, expiresAt: HarnessNow));
    }

    [Fact]
    public async Task Write_high_refund_with_proof_for_other_tool_or_arguments_is_approval_required()
    {
        await AssertRefundRequiresApprovalAsync((tool, args, executionId) =>
            ProofFor("billing.apply_credit", args, executionId));
        await AssertRefundRequiresApprovalAsync((tool, args, executionId) =>
            ProofFor(tool, """{"order_id":"ord-1","amount":10.00,"currency":"USD","reason_code":"damaged"}""", executionId));
    }

    [Fact]
    public async Task Write_high_refund_with_proof_bound_to_another_execution_or_unbound_is_approval_required()
    {
        await AssertRefundRequiresApprovalAsync((tool, args, executionId) =>
            ProofFor(tool, args, Guid.NewGuid()));
        await AssertRefundRequiresApprovalAsync((tool, args, executionId) =>
            ProofFor(tool, args, executionId) with { ExecutionId = null });
    }

    [Fact]
    public async Task Write_high_refund_with_valid_proof_executes_once_with_idempotency_key_and_audit()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("billing")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            """{"operation":"refund","resourceId":"ord-1","amount":149.99,"status":"ok","reasonCode":"damaged"}"""));
        var args = Args("""{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}""");
        var executionId = Guid.NewGuid();
        var proof = ProofFor("billing.issue_refund", args, executionId);
        var context = Context(policy: VerifiedCustomerPolicy(), executionId: executionId, stepSeq: 4, approval: proof, phase: "tool_call");

        var result = await harness.Gateway.ExecuteAsync("billing.issue_refund", args, context);

        result.Succeeded.ShouldBeTrue();
        result.Status.ShouldBe(ToolExecutionStatuses.Succeeded);
        result.Risk.ShouldBe(ToolRiskLevels.WriteHigh);
        result.IdempotentReplay.ShouldBeFalse();
        result.Output!.Value.GetProperty("operation").GetString().ShouldBe("refund");
        result.Output!.Value.GetProperty("resourceId").GetString().ShouldBe("ord-1");

        var request = harness.Factory.LastConnector!.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Post);
        request.Path.ShouldBe("api/acme-retail/billing/orders/ord-1/refunds");
        var expectedKey = ToolGateway.ComputeIdempotencyKey(TenantId, executionId, 4, "billing.issue_refund",
            ApprovalArgsHash.Compute("billing.issue_refund", args));
        request.Headers!["Idempotency-Key"].ShouldBe(expectedKey);
        using (var body = JsonDocument.Parse(request.Body!))
        {
            body.RootElement.GetProperty("amount").GetDecimal().ShouldBe(149.99m);
            body.RootElement.GetProperty("currency").GetString().ShouldBe("USD");
            body.RootElement.GetProperty("reasonCode").GetString().ShouldBe("damaged");
        }

        var record = (await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync()).ShouldHaveSingleItem();
        record.Key.ShouldBe(expectedKey);
        record.ToolName.ShouldBe("billing.issue_refund");
        record.ArgsHash.ShouldBe(ApprovalArgsHash.Compute("billing.issue_refund", args));
        record.Status.ShouldBe(ToolIdempotencyStatuses.Succeeded);
        record.Response.ShouldNotBeNull();
        record.CompletedAt.ShouldBe(HarnessNow);

        var audit = harness.Audit.Entries.ShouldHaveSingleItem();
        audit.Action.ShouldBe("tool.executed");
        audit.EntityId.ShouldBe("billing.issue_refund");
        audit.Reason.ShouldBeNull();
        var summary = SummaryOf(audit);
        summary.GetProperty("tool").GetString().ShouldBe("billing.issue_refund");
        summary.GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.Succeeded);
        summary.GetProperty("phase").GetString().ShouldBe("tool_call");
        summary.GetProperty("risk").GetString().ShouldBe(ToolRiskLevels.WriteHigh);
        summary.GetProperty("customerId").GetString().ShouldBe("cust-1");
        summary.GetProperty("approvalId").GetGuid().ShouldBe(proof.ApprovalId!.Value);
        summary.GetProperty("idempotentReplay").GetBoolean().ShouldBeFalse();
    }

    [Theory]
    [InlineData("billing.apply_credit", """{"customer_id":"cust-1","amount":42.5,"currency":"USD","reason_code":"goodwill"}""",
        "api/acme-retail/billing/customers/cust-1/credits", "credit")]
    [InlineData("billing.cancel_subscription", """{"subscription_id":"sub-1","effective":"now","reason_code":"customer_request"}""",
        "api/acme-retail/billing/subscriptions/sub-1/cancellations", "cancel_subscription")]
    public async Task Write_high_credit_and_cancel_subscription_execute_with_proof_and_idempotency_key(
        string toolName, string argsJson, string expectedPath, string expectedOperation)
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("billing")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            $$"""{"operation":"{{expectedOperation}}","resourceId":"resource-1","amount":42.5,"status":"ok"}"""));
        var args = Args(argsJson);
        var executionId = Guid.NewGuid();
        var context = Context(policy: VerifiedCustomerPolicy(), executionId: executionId, stepSeq: 4,
            approval: ProofFor(toolName, args, executionId), phase: "tool_call");

        var result = await harness.Gateway.ExecuteAsync(toolName, args, context);

        result.Succeeded.ShouldBeTrue();
        result.Output!.Value.GetProperty("operation").GetString().ShouldBe(expectedOperation);
        var request = harness.Factory.LastConnector!.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Post);
        request.Path.ShouldBe(expectedPath);
        request.Headers!["Idempotency-Key"].ShouldBe(ToolGateway.ComputeIdempotencyKey(TenantId, executionId, 4, toolName,
            ApprovalArgsHash.Compute(toolName, args)));
        var record = (await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync()).ShouldHaveSingleItem();
        record.Status.ShouldBe(ToolIdempotencyStatuses.Succeeded);
        record.ToolName.ShouldBe(toolName);
        SummaryOf(harness.Audit.Entries.ShouldHaveSingleItem()).GetProperty("customerId").GetString().ShouldBe("cust-1");
    }

    [Fact]
    public async Task Approved_email_send_executes_with_idempotency_key()
    {
        const string argsJson = """{"to":"alice@example.test","subject":"Re: your request","body":"Hello from support."}""";
        var args = Args(argsJson);
        var executionId = Guid.NewGuid();
        var context = Context(policy: VerifiedCustomerPolicy(), executionId: executionId, stepSeq: 9,
            approval: ProofFor("email.send", args, executionId), phase: "tool_call");

        await using (var unapproved = await Harness.CreateAsync(connectors: [Connector("email")]))
        {
            var denied = await unapproved.Gateway.ExecuteAsync("email.send", args, Context(policy: VerifiedCustomerPolicy()));
            denied.Status.ShouldBe(ToolExecutionStatuses.ApprovalRequired);
            denied.RuleIds!.ShouldBe(new[] { PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend });
            unapproved.Factory.Calls.ShouldBeEmpty();
        }

        await using var harness = await Harness.CreateAsync(connectors: [Connector("email")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            """{"id":"msg-1","tenant":"acme-retail","to":"alice@example.test","subject":"Re: your request","body":"Hello from support.","sentAt":"2026-12-23T09:00:00Z"}"""));

        var result = await harness.Gateway.ExecuteAsync("email.send", args, context);

        result.Succeeded.ShouldBeTrue();
        result.Risk.ShouldBe(ToolRiskLevels.WriteMedium);
        result.Output!.Value.GetProperty("id").GetString().ShouldBe("msg-1");
        var request = harness.Factory.LastConnector!.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Post);
        request.Path.ShouldBe("api/acme-retail/email/send");
        request.Headers!["Idempotency-Key"].ShouldBe(ToolGateway.ComputeIdempotencyKey(TenantId, executionId, 9, "email.send",
            ApprovalArgsHash.Compute("email.send", args)));
        (await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync()).ShouldHaveSingleItem()
            .Status.ShouldBe(ToolIdempotencyStatuses.Succeeded);
    }

    [Fact]
    public async Task Reply_auto_sends_only_when_every_auto_send_condition_holds()
    {
        var args = Args("""{"ticket_id":"ticket-1","body":"Your order was delivered."}""");
        const string autoSendSettings =
            """{"auto_send_replies":true,"auto_send_categories":["order_status"],"auto_send_confidence_min":0.85,"approval_ttl_hours":24}""";
        var autoSendPolicy = new PolicyContext
        {
            ClassificationCategory = "order_status",
            ClassificationConfidence = 0.9
        };

        await using (var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")], settingsJson: autoSendSettings))
        {
            harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
                """{"id":"ticket-1","externalId":"EXT-1","customerEmail":"alice@example.test","subject":"Where is my order?","status":"Triaging","priority":"Normal","tags":[],"notes":[],"replies":["Your order was delivered."]}"""));
            var context = Context(policy: autoSendPolicy, stepSeq: 9, phase: "reply");

            var sent = await harness.Gateway.ExecuteAsync("helpdesk.add_reply", args, context);

            sent.Succeeded.ShouldBeTrue();
            var request = harness.Factory.LastConnector!.Requests.ShouldHaveSingleItem();
            request.Path.ShouldBe("api/acme-retail/helpdesk/tickets/ticket-1/replies");
            request.Headers!["Idempotency-Key"].ShouldBe(ToolGateway.ComputeIdempotencyKey(TenantId, context.ExecutionId!.Value, 9,
                "helpdesk.add_reply", ApprovalArgsHash.Compute("helpdesk.add_reply", args)));
        }

        await using (var disabled = await Harness.CreateAsync(connectors: [Connector("helpdesk")]))
        {
            var result = await disabled.Gateway.ExecuteAsync("helpdesk.add_reply", args, Context(phase: "reply"));
            result.Status.ShouldBe(ToolExecutionStatuses.ApprovalRequired);
            result.RuleIds!.ShouldBe(new[] { PolicyRuleIds.ReplyApproval, PolicyRuleIds.AutoSend });
            disabled.Factory.Calls.ShouldBeEmpty();
        }

        await using (var otherCategory = await Harness.CreateAsync(connectors: [Connector("helpdesk")], settingsJson: autoSendSettings))
        {
            var result = await otherCategory.Gateway.ExecuteAsync("helpdesk.add_reply", args,
                Context(policy: autoSendPolicy with { ClassificationCategory = "billing_refund" }, phase: "reply"));
            result.Status.ShouldBe(ToolExecutionStatuses.ApprovalRequired);
            otherCategory.Factory.Calls.ShouldBeEmpty();
        }

        await using (var gatedPlan = await Harness.CreateAsync(connectors: [Connector("helpdesk")], settingsJson: autoSendSettings))
        {
            var result = await gatedPlan.Gateway.ExecuteAsync("helpdesk.add_reply", args,
                Context(policy: autoSendPolicy with { PlanHasBlockedOrApprovalRequiredAction = true }, phase: "reply"));
            result.Status.ShouldBe(ToolExecutionStatuses.ApprovalRequired);
            gatedPlan.Factory.Calls.ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Repeated_write_with_the_same_idempotency_context_replays_the_stored_result_without_a_second_effect()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            """{"id":"ticket-1","externalId":"EXT-1","customerEmail":"alice@example.test","subject":"Where is my order?","status":"Triaging","priority":"Normal","tags":[],"notes":["Checked order."],"replies":[]}"""));
        var args = Args("""{"ticket_id":"ticket-1","note":"Checked order."}""");
        var executionId = Guid.NewGuid();
        var context = Context(executionId: executionId, stepSeq: 7, phase: "tool_call");

        var first = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args, context);
        var replay = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args, context);

        first.Succeeded.ShouldBeTrue();
        first.IdempotentReplay.ShouldBeFalse();
        replay.Succeeded.ShouldBeTrue();
        replay.IdempotentReplay.ShouldBeTrue();
        replay.Status.ShouldBe(ToolExecutionStatuses.Succeeded);
        replay.Output!.Value.GetRawText().ShouldBe(first.Output!.Value.GetRawText());
        harness.Factory.Calls.Count.ShouldBe(1);
        harness.Factory.LastConnector!.Requests.Count.ShouldBe(1);
        var record = (await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync()).ShouldHaveSingleItem();
        record.Status.ShouldBe(ToolIdempotencyStatuses.Succeeded);
        record.Key.ShouldBe(ToolGateway.ComputeIdempotencyKey(TenantId, executionId, 7, "helpdesk.add_internal_note",
            ApprovalArgsHash.Compute("helpdesk.add_internal_note", args)));
        harness.Audit.Entries.Count.ShouldBe(2);
        harness.Audit.Entries[0].Summary!.Value.GetProperty("idempotentReplay").GetBoolean().ShouldBeFalse();
        harness.Audit.Entries[1].Summary!.Value.GetProperty("idempotentReplay").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Failed_write_marks_the_idempotency_record_failed_and_a_retry_with_the_same_key_executes()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")]);
        var attempts = 0;
        harness.Factory.Responder = (_, _) =>
        {
            attempts++;
            return attempts == 1
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))
                : Task.FromResult(JsonResponse(
                    """{"id":"ticket-1","externalId":"EXT-1","customerEmail":"alice@example.test","subject":"Where is my order?","status":"Triaging","priority":"Normal","tags":[],"notes":["Checked order."],"replies":[]}"""));
        };
        var args = Args("""{"ticket_id":"ticket-1","note":"Checked order."}""");
        var executionId = Guid.NewGuid();
        var context = Context(executionId: executionId, stepSeq: 7, phase: "tool_call");

        var failed = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args, context);
        var failedRecord = (await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync()).ShouldHaveSingleItem();
        var retried = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args, context);

        failed.Status.ShouldBe(ToolExecutionStatuses.Error);
        failed.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorError);
        failed.Error.ShouldBe("Connector returned HTTP 503.");
        failedRecord.Status.ShouldBe(ToolIdempotencyStatuses.Failed);
        failedRecord.Response.ShouldBeNull();
        retried.Succeeded.ShouldBeTrue();
        retried.IdempotentReplay.ShouldBeFalse();
        harness.Factory.Calls.Count.ShouldBe(2);

        harness.Db.ChangeTracker.Clear();
        var record = (await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync()).ShouldHaveSingleItem();
        record.Status.ShouldBe(ToolIdempotencyStatuses.Succeeded);
        record.Response.ShouldNotBeNull();
        record.CompletedAt.ShouldBe(HarnessNow);
        harness.Audit.Entries.Count.ShouldBe(2);
        harness.Audit.Entries[0].Reason.ShouldBe(ToolErrorCodes.ConnectorError);
        harness.Audit.Entries[0].Summary!.Value.GetProperty("errorCode").GetString().ShouldBe(ToolErrorCodes.ConnectorError);
    }

    [Fact]
    public async Task In_progress_conflicting_or_corrupt_idempotency_records_fail_closed_without_a_connector_call()
    {
        const string argsJson = """{"ticket_id":"ticket-1","note":"Checked order."}""";
        var args = Args(argsJson);
        var argsHash = ApprovalArgsHash.Compute("helpdesk.add_internal_note", args);
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")]);

        harness.Db.IdempotencyRecords.Add(IdempotencyRow("key-in-progress", "helpdesk.add_internal_note", argsHash, ToolIdempotencyStatuses.InProgress));
        harness.Db.IdempotencyRecords.Add(IdempotencyRow("key-conflict", "helpdesk.update_ticket", argsHash, ToolIdempotencyStatuses.Succeeded));
        var corrupt = IdempotencyRow("key-corrupt", "helpdesk.add_internal_note", argsHash, ToolIdempotencyStatuses.Succeeded);
        corrupt.Response = null;
        harness.Db.IdempotencyRecords.Add(corrupt);
        await harness.Db.SaveChangesAsync();

        var inProgress = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args,
            Context(idempotencyKey: "key-in-progress", stepSeq: null));
        var conflict = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args,
            Context(idempotencyKey: "key-conflict", stepSeq: null));
        var corruptReplay = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args,
            Context(idempotencyKey: "key-corrupt", stepSeq: null));

        inProgress.Status.ShouldBe(ToolExecutionStatuses.Error);
        inProgress.ErrorCode.ShouldBe(ToolErrorCodes.IdempotencyInProgress);
        conflict.Status.ShouldBe(ToolExecutionStatuses.Error);
        conflict.ErrorCode.ShouldBe(ToolErrorCodes.IdempotencyReplayFailed);
        corruptReplay.Status.ShouldBe(ToolExecutionStatuses.Error);
        corruptReplay.ErrorCode.ShouldBe(ToolErrorCodes.IdempotencyReplayFailed);
        harness.Factory.Calls.ShouldBeEmpty();
        harness.Audit.Entries.Count.ShouldBe(3);
        harness.Audit.Entries.Select(entry => entry.Reason).ShouldBe(new[]
        {
            ToolErrorCodes.IdempotencyInProgress, ToolErrorCodes.IdempotencyReplayFailed, ToolErrorCodes.IdempotencyReplayFailed
        });
    }

    [Fact]
    public async Task Stale_in_progress_record_is_taken_over_after_the_lease_and_reuses_the_same_key()
    {
        const string argsJson = """{"ticket_id":"ticket-1","note":"Checked order."}""";
        var args = Args(argsJson);
        var argsHash = ApprovalArgsHash.Compute("helpdesk.add_internal_note", args);
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            """{"id":"ticket-1","externalId":"EXT-1","customerEmail":"alice@example.test","subject":"Where is my order?","status":"Triaging","priority":"Normal","tags":[],"notes":["Checked order."],"replies":[]}"""));
        harness.Db.IdempotencyRecords.Add(IdempotencyRow("key-stale", "helpdesk.add_internal_note", argsHash, ToolIdempotencyStatuses.InProgress));
        await harness.Db.SaveChangesAsync();
        var context = Context(idempotencyKey: "key-stale", stepSeq: null);

        var fresh = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args, context);
        fresh.Status.ShouldBe(ToolExecutionStatuses.Error);
        fresh.ErrorCode.ShouldBe(ToolErrorCodes.IdempotencyInProgress);
        harness.Factory.Calls.ShouldBeEmpty();

        harness.Time.Advance(ToolGateway.InProgressLeaseDuration + TimeSpan.FromSeconds(1));
        var recovered = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args, context);
        recovered.Succeeded.ShouldBeTrue();
        recovered.IdempotentReplay.ShouldBeFalse();
        harness.Factory.Calls.Count.ShouldBe(1);
        harness.Factory.LastConnector!.Requests.ShouldHaveSingleItem().Headers!["Idempotency-Key"].ShouldBe("key-stale");

        harness.Db.ChangeTracker.Clear();
        var record = (await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync()).ShouldHaveSingleItem();
        record.Status.ShouldBe(ToolIdempotencyStatuses.Succeeded);
        record.CreatedAt.ShouldBe(HarnessNow + ToolGateway.InProgressLeaseDuration + TimeSpan.FromSeconds(1));
        record.CompletedAt.ShouldBe(record.CreatedAt);
        record.Response.ShouldNotBeNull();

        var replay = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args, context);
        replay.Succeeded.ShouldBeTrue();
        replay.IdempotentReplay.ShouldBeTrue();
        harness.Factory.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Write_without_execution_context_or_explicit_key_is_rejected_before_idempotency()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")]);
        var context = new ToolInvocationContext
        {
            CorrelationId = "corr-tool-test",
            Phase = "tool_call",
            Policy = new PolicyContext { AllowedTools = AllToolNames }
        };

        var result = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note",
            Args("""{"ticket_id":"ticket-1","note":"Checked order."}"""), context);

        result.Status.ShouldBe(ToolExecutionStatuses.Error);
        result.ErrorCode.ShouldBe(ToolErrorCodes.IdempotencyContextRequired);
        harness.Factory.Calls.ShouldBeEmpty();
        (await harness.Db.IdempotencyRecords.ToListAsync()).ShouldBeEmpty();
        var audit = harness.Audit.Entries.ShouldHaveSingleItem();
        audit.Reason.ShouldBe(ToolErrorCodes.IdempotencyContextRequired);
        audit.CorrelationId.ShouldBe("corr-tool-test");
    }

    [Fact]
    public async Task Explicit_idempotency_key_must_be_bounded_and_is_forwarded_to_the_connector()
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("helpdesk")]);
        harness.Factory.Responder = (_, _) => Task.FromResult(JsonResponse(
            """{"id":"ticket-1","externalId":"EXT-1","customerEmail":"alice@example.test","subject":"Where is my order?","status":"Triaging","priority":"Normal","tags":[],"notes":["Checked order."],"replies":[]}"""));
        var args = Args("""{"ticket_id":"ticket-1","note":"Checked order."}""");

        var tooLong = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args,
            Context(idempotencyKey: new string('k', 201), stepSeq: null));
        var accepted = await harness.Gateway.ExecuteAsync("helpdesk.add_internal_note", args,
            Context(idempotencyKey: "synthetic-idem-key-1", stepSeq: null));

        tooLong.ErrorCode.ShouldBe(ToolErrorCodes.IdempotencyContextRequired);
        accepted.Succeeded.ShouldBeTrue();
        harness.Factory.Calls.Count.ShouldBe(1);
        harness.Factory.LastConnector!.Requests.ShouldHaveSingleItem().Headers!["Idempotency-Key"].ShouldBe("synthetic-idem-key-1");
        (await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync()).ShouldHaveSingleItem().Key.ShouldBe("synthetic-idem-key-1");
    }

    private static async Task AssertRefundRequiresApprovalAsync(Func<string, JsonElement, Guid, ToolApprovalProof?> proofFactory)
    {
        await using var harness = await Harness.CreateAsync(connectors: [Connector("billing")]);
        var args = Args("""{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}""");
        var executionId = Guid.NewGuid();

        var result = await harness.Gateway.ExecuteAsync("billing.issue_refund", args,
            Context(policy: VerifiedCustomerPolicy(), executionId: executionId, stepSeq: 4,
                approval: proofFactory("billing.issue_refund", args, executionId), phase: "tool_call"));

        result.Status.ShouldBe(ToolExecutionStatuses.ApprovalRequired);
        result.ErrorCode.ShouldBe(ToolErrorCodes.ApprovalRequired);
        result.RuleIds!.ShouldBe(new[] { PolicyRuleIds.WriteHighApproval });
        result.Succeeded.ShouldBeFalse();
        harness.Factory.Calls.ShouldBeEmpty();
        (await harness.Db.IdempotencyRecords.ToListAsync()).ShouldBeEmpty();
        var summary = SummaryOf(harness.Audit.Entries.ShouldHaveSingleItem());
        summary.GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.ApprovalRequired);
        summary.GetProperty("approvalId").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    private static ToolInvocationContext Context(
        string[]? allowedTools = null,
        PolicyContext? policy = null,
        ToolApprovalProof? approval = null,
        Guid? executionId = null,
        int? stepSeq = 1,
        string? idempotencyKey = null,
        string phase = "test")
    {
        var effective = policy ?? new PolicyContext();
        if (allowedTools is not null) effective = effective with { AllowedTools = allowedTools };
        else if (effective.AllowedTools.Count == 0) effective = effective with { AllowedTools = AllToolNames };
        return new ToolInvocationContext
        {
            ExecutionId = executionId ?? Guid.NewGuid(),
            CorrelationId = "corr-tool-test",
            StepSeq = stepSeq,
            Phase = phase,
            IdempotencyKey = idempotencyKey,
            Approval = approval,
            Policy = effective,
            CustomerId = effective.VerifiedCustomerId
        };
    }

    private static PolicyContext VerifiedCustomerPolicy(bool includeSubscription = true, string orderCustomerId = "cust-1", string? verifiedCustomerId = "cust-1")
    {
        var order = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["id"] = "ord-1",
            ["customerId"] = orderCustomerId,
            ["status"] = "Delivered",
            ["delivered_at"] = "2026-12-01T00:00:00Z",
            ["total"] = 149.99m,
            ["refunded"] = 0m,
            ["currency"] = "USD"
        });
        var subscription = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["id"] = "sub-1",
            ["customerId"] = "cust-1",
            ["status"] = "active"
        });
        return new PolicyContext
        {
            VerifiedCustomerId = verifiedCustomerId,
            Orders = [order],
            Subscription = includeSubscription ? subscription : null,
            ClassificationCategory = "order_status",
            ClassificationConfidence = 0.9
        };
    }

    private static ToolApprovalProof ProofFor(string tool, JsonElement args, Guid? executionId,
        DateTimeOffset? expiresAt = null, string? argsHash = null)
    {
        var approvalId = Guid.NewGuid();
        return new ToolApprovalProof(
            tool,
            argsHash ?? ApprovalArgsHash.Compute(tool, args),
            expiresAt ?? HarnessNow.AddHours(1),
            "Approved",
            approvalId,
            Guid.NewGuid(),
            HarnessNow.AddMinutes(-5),
            executionId);
    }

    private static ToolApprovalProof ProofFor(string tool, string argsJson, Guid? executionId,
        DateTimeOffset? expiresAt = null, string? argsHash = null) =>
        ProofFor(tool, Args(argsJson), executionId, expiresAt, argsHash);

    private static IdempotencyRecord IdempotencyRow(string key, string toolName, string argsHash, string status) => new()
    {
        Id = Guid.CreateVersion7(),
        TenantId = TenantId,
        Key = key,
        ToolName = toolName,
        ArgsHash = argsHash,
        Status = status,
        CreatedAt = HarnessNow,
        CompletedAt = status == ToolIdempotencyStatuses.InProgress ? null : HarnessNow
    };

    private static ToolPolicy ToolPolicyRow(string toolName, bool enabled = true, bool? requiresApprovalOverride = null, int? maxPerHour = null) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = TenantId,
        ToolName = toolName,
        Enabled = enabled,
        RequiresApprovalOverride = requiresApprovalOverride,
        MaxPerHour = maxPerHour,
        UpdatedAt = HarnessNow
    };

    private static JsonElement SummaryOf(AuditWriteRequest entry)
    {
        entry.Summary.ShouldNotBeNull();
        return entry.Summary!.Value;
    }

    private static JsonElement Args(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static Connector Connector(string kind, bool enabled = true, string? baseUrl = null, Guid? tenantId = null) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId ?? TenantId,
        Kind = kind,
        Name = $"Demo {kind}",
        BaseUrl = baseUrl ?? $"https://{kind}.example.test",
        AuthType = "none",
        IsEnabled = enabled
    };

    private sealed class Harness : IAsyncDisposable
    {
        private Harness(TriagentDbContext db, MutableTenantContext tenantContext, FakeConnectorFactory factory,
            FakeKnowledgeBaseSearch knowledgeBase, RecordingAuditLog audit, OrchestratorTestTimeProvider time, ToolGateway gateway)
        {
            Db = db;
            TenantContext = tenantContext;
            Factory = factory;
            KnowledgeBase = knowledgeBase;
            Audit = audit;
            Time = time;
            Gateway = gateway;
        }

        public TriagentDbContext Db { get; }
        public MutableTenantContext TenantContext { get; }
        public FakeConnectorFactory Factory { get; }
        public FakeKnowledgeBaseSearch KnowledgeBase { get; }
        public RecordingAuditLog Audit { get; }
        public OrchestratorTestTimeProvider Time { get; }
        public ToolGateway Gateway { get; }

        public static async Task<Harness> CreateAsync(
            bool hasTenant = true,
            Guid? tenantId = null,
            bool seedTenant = true,
            Connector[]? connectors = null,
            bool allowPrivateNetworks = false,
            ToolPolicy[]? policies = null,
            string? settingsJson = null)
        {
            var resolvedTenantId = hasTenant ? tenantId ?? TenantId : (Guid?)null;
            var tenantContext = new MutableTenantContext(resolvedTenantId);
            var options = new DbContextOptionsBuilder<TriagentDbContext>()
                .UseInMemoryDatabase($"tools-{Guid.NewGuid():N}")
                .Options;
            var db = new ToolTestDbContext(options, tenantContext);
            if (seedTenant)
            {
                db.Tenants.Add(new Tenant
                {
                    Id = resolvedTenantId ?? tenantId ?? TenantId,
                    Name = "Acme Retail",
                    Slug = "acme-retail",
                    Settings = JsonDocument.Parse(settingsJson ?? "{}")
                });
            }
            foreach (var connector in connectors ?? []) db.Connectors.Add(connector);
            foreach (var policy in policies ?? []) db.ToolPolicies.Add(policy);
            await db.SaveChangesAsync();

            var factory = new FakeConnectorFactory();
            var knowledgeBase = new FakeKnowledgeBaseSearch();
            var audit = new RecordingAuditLog();
            var time = new OrchestratorTestTimeProvider(HarnessNow);
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Connectors:AllowPrivateNetworks"] = allowPrivateNetworks ? "true" : "false"
                })
                .Build();
            var gateway = new ToolGateway(db, factory, knowledgeBase, configuration, tenantContext, audit,
                NullLogger<ToolGateway>.Instance, time);
            return new Harness(db, tenantContext, factory, knowledgeBase, audit, time, gateway);
        }

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private sealed class RecordingAuditLog : IAuditLog
    {
        public List<AuditWriteRequest> Entries { get; } = [];

        public void Write(AuditWriteRequest entry) => Entries.Add(entry);

        public Task<AuditEventPage> ReadAsync(AuditEventFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AuditEventPage([], 0, filter.Page, filter.PageSize));
    }

    private sealed class MutableTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; set; } = tenantId;
    }

    private sealed class FakeKnowledgeBaseSearch : IKnowledgeBaseSearch
    {
        public List<(string Query, int TopK)> Calls { get; } = [];
        public IReadOnlyList<KnowledgeBaseHit> Result { get; set; } = [];
        public Exception? Exception { get; set; }

        public Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default)
        {
            Calls.Add((query, topK));
            if (Exception is not null) throw Exception;
            return Task.FromResult(Result);
        }
    }

    private sealed record FactoryCall(string Name, Uri BaseAddress, TimeSpan Timeout, bool AllowPrivateNetworks, int MaxRetries);

    private sealed record RecordedConnectorRequest(
        HttpMethod Method,
        string Path,
        string? Body,
        string? ContentType,
        IReadOnlyDictionary<string, string>? Headers);

    private sealed class FakeConnectorFactory : IConnectorFactory
    {
        public List<FactoryCall> Calls { get; } = [];
        public StubConnector? LastConnector { get; private set; }
        public Exception? CreateException { get; set; }
        public Func<ConnectorRequest, CancellationToken, Task<HttpResponseMessage>> Responder { get; set; } =
            (_, _) => throw new InvalidOperationException("No responder configured.");

        public IConnector Create(string name) => throw new NotSupportedException();

        public IConnector Create(string name, Uri baseAddress, TimeSpan timeout, bool allowPrivateNetworks = false, int maxRetries = 0)
        {
            Calls.Add(new FactoryCall(name, baseAddress, timeout, allowPrivateNetworks, maxRetries));
            if (CreateException is not null) throw CreateException;
            LastConnector = new StubConnector(name, this);
            return LastConnector;
        }
    }

    private sealed class StubConnector(string name, FakeConnectorFactory factory) : IConnector
    {
        public string Name => name;
        public bool Disposed { get; private set; }
        public List<RecordedConnectorRequest> Requests { get; } = [];

        public Task<HttpResponseMessage> SendAsync(ConnectorRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(new RecordedConnectorRequest(
                request.Method,
                request.RelativePath,
                request.Content.IsEmpty ? null : Encoding.UTF8.GetString(request.Content.Span),
                request.ContentType,
                request.Headers));
            return factory.Responder(request, cancellationToken);
        }

        public void Dispose() => Disposed = true;
    }
}
