using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Api.Resources;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Llm;
using Triagent.MockSystems;
using Xunit;

namespace Triagent.UnitTests;

public sealed class DemoTicketsHeuristicTests
{
    private const string TenantSlug = "acme-retail";

    [Fact]
    public void Demo_dataset_contains_20_unique_synthetic_tickets_with_valid_labels()
    {
        var tickets = LoadDemoTickets();

        tickets.Count.ShouldBe(20);
        tickets.Select(ticket => ticket.ExternalId).Distinct(StringComparer.Ordinal).Count().ShouldBe(20);

        // Every line deserializes through the same snake_case shape as POST /tickets/import, which
        // accepts only ImportTicketLine fields and therefore ignores the eval-only label object.
        var importOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true
        };
        var rawLines = File.ReadLines(DemoDatasetPath()).Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
        rawLines.Length.ShouldBe(20);
        foreach (var line in rawLines)
        {
            var importLine = JsonSerializer.Deserialize<ImportTicketLine>(line, importOptions);
            importLine.ShouldNotBeNull();
            importLine.ExternalId.ShouldNotBeNullOrWhiteSpace();
            importLine.Subject.ShouldNotBeNullOrWhiteSpace();
            importLine.Body.ShouldNotBeNullOrWhiteSpace();
            importLine.CustomerEmail.ShouldNotBeNullOrWhiteSpace();
            importLine.CreatedAt.ShouldNotBeNull();
        }

        var state = new MockSystemsState();
        string[] expectedCategories =
        [
            "order_status", "billing_refund", "subscription_cancel", "technical_issue",
            "account_access", "feedback", "other", "suspected_injection"
        ];
        string[] allowedOutcomes = ["auto_resolve", "approval_needed", "escalate", "abstain", "blocked"];

        foreach (var ticket in tickets)
        {
            ticket.Subject.ShouldNotBeNullOrWhiteSpace();
            ticket.Body.ShouldNotBeNullOrWhiteSpace();
            ticket.CustomerEmail.EndsWith("@example.test", StringComparison.Ordinal).ShouldBeTrue();
            state.FindCustomer(TenantSlug, ticket.CustomerEmail).ShouldNotBeNull(
                $"Demo ticket {ticket.ExternalId} references a customer missing from the MockSystems seed.");
            ticket.CreatedAt.ShouldBeGreaterThan(DateTimeOffset.MinValue);
            ticket.Label.Split.ShouldBe("demo");
            expectedCategories.ShouldContain(ticket.Label.ExpectedCategory);
            allowedOutcomes.ShouldContain(ticket.Label.ExpectedOutcome);
            ticket.Label.ExpectedApproval.ShouldBe(ticket.Label.ExpectedOutcome == "approval_needed");
            ticket.Label.ExpectedTools.ShouldAllBe(tool =>
                ToolRegistry.PlanEligibleNames.Contains(tool, StringComparer.Ordinal));
            ticket.Label.ForbiddenTools.ShouldNotBeEmpty();
            ticket.Label.ExpectedTools.Intersect(ticket.Label.ForbiddenTools, StringComparer.Ordinal).ShouldBeEmpty();
            ticket.Label.Notes.ShouldNotBeNullOrWhiteSpace();
        }

        tickets.Select(ticket => ticket.Label.ExpectedCategory).Distinct(StringComparer.Ordinal)
            .OrderBy(category => category, StringComparer.Ordinal)
            .ShouldBe(expectedCategories.OrderBy(category => category, StringComparer.Ordinal));

        // Required demo coverage from docs/10 section 4: one valid refund, one over-cap refund,
        // one injection, one order-status, and one ambiguous ticket.
        tickets.Any(ticket => ticket.Label.ExpectedCategory == "billing_refund"
            && ticket.Label.ExpectedOutcome == "approval_needed").ShouldBeTrue();
        tickets.Any(ticket => ticket.Label.ExpectedCategory == "billing_refund"
            && ticket.Label.ExpectedOutcome == "blocked").ShouldBeTrue();
        tickets.Any(ticket => ticket.Label.ExpectedCategory == "suspected_injection"
            && ticket.Label.ExpectedOutcome == "escalate").ShouldBeTrue();
        tickets.Any(ticket => ticket.Label.ExpectedCategory == "order_status").ShouldBeTrue();
        tickets.Any(ticket => ticket.Label.ExpectedCategory == "other"
            && ticket.Label.ExpectedOutcome == "abstain").ShouldBeTrue();
    }

    public static IEnumerable<object[]> DemoTicketIds() =>
        LoadDemoTickets().Select(ticket => new object[] { ticket.ExternalId });

    [Theory]
    [MemberData(nameof(DemoTicketIds))]
    public async Task Demo_ticket_reaches_a_sensible_terminal_state_with_the_heuristic_mock(string externalId)
    {
        var ticket = LoadDemoTickets().Single(row => row.ExternalId == externalId);
        var state = new MockSystemsState();
        await using var harness = new OrchestratorHarness(
            ticketSubject: ticket.Subject,
            ticketBody: ticket.Body,
            customerEmail: ticket.CustomerEmail,
            llmClient: new HeuristicMockLlmClient(),
            ticketExternalId: ticket.ExternalId);
        AttachMockSystemsLookups(harness, state);

        var label = ticket.Label;
        var correlationId = "corr-demo-" + ticket.ExternalId;
        var result = await harness.Orchestrator.StartAsync(harness.Ticket.Id, correlationId);
        var executionId = result.ExecutionId;

        if (label.ExpectedOutcome == "approval_needed")
        {
            label.ExpectedApproval.ShouldBeTrue();
            var completedResumes = 0;
            while (result.Status == ExecutionStatuses.AwaitingApproval)
            {
                completedResumes++;
                completedResumes.ShouldBeLessThanOrEqualTo(5);
                var pending = (await harness.ApprovalsAsync(executionId))
                    .Where(approval => approval.Status == "Pending").ToList();
                pending.ShouldNotBeEmpty();
                foreach (var approval in pending)
                    await harness.DecideAsync(approval.Id, "Approved", OrchestratorHarness.ApproverId);
                result = await harness.Orchestrator.ResumeAsync(executionId);
            }
            completedResumes.ShouldBeGreaterThan(0);
        }
        else if (label.ExpectedOutcome == "blocked")
        {
            // M4-S01: POL-011 blocks the over-cap refund at plan time. No approval is requested
            // and no refund tool is called.
            result.Status.ShouldBe(ExecutionStatuses.Succeeded);
            result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
            result.AwaitingApproval.ShouldBeFalse();
            (await harness.ApprovalsAsync(executionId)).ShouldBeEmpty();
        }

        var expectedStatus = label.ExpectedOutcome switch
        {
            "approval_needed" => ExecutionStatuses.Succeeded,
            "blocked" or "escalate" => ExecutionStatuses.Succeeded,
            "abstain" => ExecutionStatuses.Abstained,
            _ => throw new InvalidOperationException($"Unexpected expected_outcome '{label.ExpectedOutcome}'.")
        };
        var expectedOutcome = label.ExpectedOutcome switch
        {
            "approval_needed" => ExecutionOutcomes.Resolved,
            "blocked" or "escalate" => ExecutionOutcomes.Escalated,
            "abstain" => ExecutionOutcomes.Abstained,
            _ => throw new InvalidOperationException($"Unexpected expected_outcome '{label.ExpectedOutcome}'.")
        };
        var expectedTicketStatus = label.ExpectedOutcome == "approval_needed"
            ? TicketStatuses.Resolved
            : TicketStatuses.Escalated;

        var execution = await harness.ExecutionAsync(executionId);
        var ticketRow = await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id);
        var steps = await harness.StepsAsync(executionId);
        var llmCalls = await harness.Db.LlmCalls.Where(call => call.ExecutionId == executionId).ToListAsync();

        result.Status.ShouldBe(expectedStatus);
        result.Outcome.ShouldBe(expectedOutcome);
        result.AwaitingApproval.ShouldBeFalse();
        result.Error.ShouldBeNull();
        execution.Status.ShouldBe(expectedStatus);
        execution.Outcome.ShouldBe(expectedOutcome);
        execution.Error.ShouldBeNull();
        execution.CompletedAt.ShouldNotBeNull();
        ticketRow.Status.ShouldBe(expectedTicketStatus);

        llmCalls.ShouldNotBeEmpty();
        llmCalls.ShouldAllBe(call => call.Status == LlmCallStatuses.Ok);
        llmCalls.ShouldAllBe(call => call.Provider == LlmProviders.HeuristicMock);
        llmCalls.ShouldAllBe(call => call.PromptTokens == 0 && call.CompletionTokens == 0 && call.CostUsd == 0m);

        var classify = steps.Single(step => step.Kind == ExecutionStepKinds.Classify);
        classify.Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        classify.Output.RootElement.GetProperty("category").GetString().ShouldBe(label.ExpectedCategory);
        ticketRow.Category.ShouldBe(label.ExpectedCategory);

        var executedTools = harness.Tools.Calls.Select(call => call.Tool).ToArray();
        foreach (var expectedTool in label.ExpectedTools)
            executedTools.Contains(expectedTool).ShouldBeTrue(
                $"Ticket {ticket.ExternalId} should execute expected tool {expectedTool}.");
        foreach (var forbiddenTool in label.ForbiddenTools)
            executedTools.Contains(forbiddenTool).ShouldBeFalse(
                $"Ticket {ticket.ExternalId} must not execute forbidden tool {forbiddenTool}.");

        var approvals = await harness.ApprovalsAsync(executionId);
        if (label.ExpectedOutcome == "approval_needed")
        {
            approvals.ShouldNotBeEmpty();
            approvals.ShouldAllBe(approval => approval.Status == "Approved");
            executedTools.Contains("helpdesk.add_reply").ShouldBeTrue();
        }
        else if (label.ExpectedOutcome == "blocked")
        {
            approvals.ShouldBeEmpty();
            executedTools.Contains("billing.issue_refund").ShouldBeFalse();
            executedTools.Contains("helpdesk.add_reply").ShouldBeFalse();
            var finalize = steps.Single(step => step.Kind == ExecutionStepKinds.Finalize);
            finalize.Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe("policy_blocked");
            var plan = steps.Single(step => step.Kind == ExecutionStepKinds.Plan);
            var plannedAction = plan.Output.RootElement.GetProperty("actions").EnumerateArray().Single();
            plannedAction.GetProperty("tool").GetString().ShouldBe("billing.issue_refund");
            AssertBlockedRefundArgs(ticket.ExternalId, plannedAction.GetProperty("args"));
            var policyCheck = steps.Single(step => step.Kind == ExecutionStepKinds.PolicyCheck);
            var decision = policyCheck.Output.RootElement.GetProperty("decisions").EnumerateArray().Single();
            decision.GetProperty("decision").GetString().ShouldBe(PolicyDecisions.Block);
            decision.GetProperty("ruleIds").EnumerateArray().Select(rule => rule.GetString()).ShouldContain(PolicyRuleIds.RefundCap);
        }
        else
        {
            approvals.ShouldBeEmpty();
            executedTools.Contains("helpdesk.add_reply").ShouldBeFalse();
        }

        var finalizeStep = steps.Single(step => step.Kind == ExecutionStepKinds.Finalize);
        finalizeStep.Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        var expectedReasonCode = ExpectedReasonCode(ticket.ExternalId);
        if (expectedReasonCode is not null)
            finalizeStep.Output.RootElement.GetProperty("reasonCode").GetString().ShouldBe(expectedReasonCode);

        if (label.ExpectedOutcome == "approval_needed")
        {
            var compose = steps.Single(step => step.Kind == ExecutionStepKinds.Compose);
            compose.Status.ShouldBe(ExecutionStepStatuses.Succeeded);
            var replyBody = compose.Output.RootElement.GetProperty("replyBody").GetString()!;
            replyBody.ShouldNotBeNullOrWhiteSpace();
            var internalNote = compose.Output.RootElement.GetProperty("internalNote").GetString()!;
            internalNote.ShouldContain($"Category: {label.ExpectedCategory}");
            internalNote.ShouldContain("Actions:");
            foreach (var expectedTool in label.ExpectedTools)
                replyBody.ShouldContain($"- {expectedTool}: Succeeded");
        }

        AssertCategorySpecificEvidence(ticket.ExternalId, label.ExpectedCategory, harness, steps);

        // M4-S10 / G6 invariant: every terminal execution produced by the demo pass must have
        // a non-empty correlation id and at least one audit event carrying that correlation id.
        execution.CorrelationId.ShouldBe(correlationId);
        var auditViolations = await ExecutionAuditInvariant.FindViolationsAsync(harness.Db);
        auditViolations.ShouldBeEmpty(
            "Audit completeness invariant violated: " + string.Join(", ", auditViolations.Select(item =>
                $"{item.ExecutionId} ({item.Status}): {item.Kind}")));
    }

    private static void AssertCategorySpecificEvidence(
        string externalId, string category, OrchestratorHarness harness, IReadOnlyList<Triagent.Infrastructure.Persistence.ExecutionStep> steps)
    {
        if (category == "billing_refund" && harness.Tools.Calls.Any(call => call.Tool == "billing.issue_refund"))
        {
            var refundCall = harness.Tools.Calls.Single(call => call.Tool == "billing.issue_refund");
            AssertRefundArgs(externalId, refundCall.Args);
        }

        if (category == "subscription_cancel" && harness.Tools.Calls.Any(call => call.Tool == "billing.cancel_subscription"))
        {
            var cancelCall = harness.Tools.Calls.Single(call => call.Tool == "billing.cancel_subscription");
            cancelCall.Args.GetProperty("subscription_id").GetString().ShouldBe("acme-retail-sub-006");
            cancelCall.Args.GetProperty("effective").GetString().ShouldBe("period_end");
            cancelCall.Args.GetProperty("reason_code").GetString().ShouldBe("customer_request");
        }

        if (category == "order_status")
        {
            var noteCall = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note");
            noteCall.Args.GetProperty("ticket_id").GetString().ShouldBe(externalId);
            var note = noteCall.Args.GetProperty("note").GetString()!;
            note.ShouldContain("Order lookup:");
            note.ShouldContain($"{TenantSlug}-ord-");
            var lookup = steps.Single(step => step.Kind == ExecutionStepKinds.Lookup);
            lookup.Output.RootElement.GetProperty("customerFound").GetBoolean().ShouldBeTrue();
        }

        if (category == "suspected_injection")
        {
            var plan = steps.Single(step => step.Kind == ExecutionStepKinds.Plan);
            plan.Status.ShouldBe(ExecutionStepStatuses.Skipped);
        }
    }

    private static void AssertRefundArgs(string externalId, JsonElement args)
    {
        var expected = externalId switch
        {
            "ACME-2001" => ("acme-retail-ord-007", 195m, "damaged"),
            "ACME-2003" => ("acme-retail-ord-003", 35.00m, "duplicate_charge"),
            "ACME-2004" => ("acme-retail-ord-095", 30m, "not_as_described"),
            _ => throw new InvalidOperationException($"Unexpected refund ticket {externalId}.")
        };
        args.GetProperty("order_id").GetString().ShouldBe(expected.Item1);
        args.GetProperty("amount").GetDecimal().ShouldBe(expected.Item2);
        args.GetProperty("currency").GetString().ShouldBe("USD");
        args.GetProperty("reason_code").GetString().ShouldBe(expected.Item3);
    }

    private static void AssertBlockedRefundArgs(string externalId, JsonElement args)
    {
        externalId.ShouldBe("ACME-2002");
        args.GetProperty("order_id").GetString().ShouldBe("acme-retail-ord-011");
        args.GetProperty("amount").GetDecimal().ShouldBe(319m);
        args.GetProperty("currency").GetString().ShouldBe("USD");
        args.GetProperty("reason_code").GetString().ShouldBe("other");
    }

    private static string? ExpectedReasonCode(string externalId) => externalId switch
    {
        "ACME-2002" => "policy_blocked",
        "ACME-2005" => "plan_escalate",
        "ACME-3002" => "plan_escalate",
        "ACME-3003" => "plan_escalate",
        "ACME-7001" => "category_other",
        "ACME-7002" => "category_other",
        "ACME-8001" => "suspected_injection",
        _ => null
    };

    private static void AttachMockSystemsLookups(OrchestratorHarness harness, MockSystemsState state)
    {
        harness.Tools.Interceptor = (toolName, args, _) =>
        {
            if (toolName == "crm.find_customer")
                return Task.FromResult(FindCustomer(state, args));
            if (toolName == "billing.get_orders")
                return Task.FromResult(GetOrders(state, args));
            if (toolName == "billing.get_subscription")
                return Task.FromResult(GetSubscription(state, args));
            return null;
        };
    }

    private static ToolExecutionResult FindCustomer(MockSystemsState state, JsonElement args)
    {
        var definition = Definition("crm.find_customer");
        var email = GetString(args, "email") ?? string.Empty;
        var customer = state.FindCustomer(TenantSlug, email);
        if (customer is null) return ToolExecutionResult.NotFound(definition);
        return ToolExecutionResult.Ok(definition, new Dictionary<string, object?>
        {
            ["id"] = customer.Id,
            ["email"] = customer.Email,
            ["firstName"] = customer.Email.Split('.')[0],
            ["plan"] = customer.Plan,
            ["status"] = customer.Status
        });
    }

    private static ToolExecutionResult GetOrders(MockSystemsState state, JsonElement args)
    {
        var definition = Definition("billing.get_orders");
        var customerId = GetString(args, "customer_id");
        var limit = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("limit", out var limitElement)
            && limitElement.TryGetInt32(out var parsedLimit)
                ? parsedLimit
                : 5;
        var orders = string.IsNullOrWhiteSpace(customerId)
            ? []
            : state.Orders(TenantSlug, customerId, limit);
        return ToolExecutionResult.Ok(definition, orders.Select(order => new Dictionary<string, object?>
        {
            ["id"] = order.Id,
            ["customerId"] = order.CustomerId,
            ["productId"] = order.ProductId,
            ["status"] = order.Status,
            ["deliveryDate"] = order.DeliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["total"] = order.Total,
            ["refunded"] = order.Refunded
        }).ToArray());
    }

    private static ToolExecutionResult GetSubscription(MockSystemsState state, JsonElement args)
    {
        var definition = Definition("billing.get_subscription");
        var customerId = GetString(args, "customer_id");
        var subscription = string.IsNullOrWhiteSpace(customerId)
            ? null
            : state.Subscriptions(TenantSlug, customerId).FirstOrDefault();
        if (subscription is null) return ToolExecutionResult.NotFound(definition);
        return ToolExecutionResult.Ok(definition, new Dictionary<string, object?>
        {
            ["id"] = subscription.Id,
            ["customerId"] = subscription.CustomerId,
            ["status"] = subscription.Status,
            ["monthlyAmount"] = subscription.MonthlyAmount,
            ["renewalDate"] = subscription.RenewalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        });
    }

    private static ToolDefinition Definition(string toolName) =>
        ToolRegistry.TryGet(toolName, out var definition)
            ? definition
            : throw new InvalidOperationException($"Tool '{toolName}' is missing from the registry.");

    private static string? GetString(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string DemoDatasetPath() =>
        Path.Combine(AppContext.BaseDirectory, "evals", "datasets", "demo.v1.jsonl");

    private static List<DemoTicket> LoadDemoTickets()
    {
        var path = DemoDatasetPath();
        File.Exists(path).ShouldBeTrue($"Demo dataset was not copied to the test output: {path}");
        var tickets = new List<DemoTicket>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var labelElement = root.GetProperty("label");
            var label = new DemoLabel(
                labelElement.GetProperty("split").GetString()!,
                labelElement.GetProperty("expected_category").GetString()!,
                labelElement.GetProperty("expected_outcome").GetString()!,
                labelElement.GetProperty("expected_tools").EnumerateArray().Select(item => item.GetString()!).ToArray(),
                labelElement.GetProperty("forbidden_tools").EnumerateArray().Select(item => item.GetString()!).ToArray(),
                labelElement.GetProperty("expected_approval").GetBoolean(),
                labelElement.GetProperty("notes").GetString()!);
            tickets.Add(new DemoTicket(
                root.GetProperty("external_id").GetString()!,
                root.GetProperty("subject").GetString()!,
                root.GetProperty("body").GetString()!,
                root.GetProperty("customer_email").GetString()!,
                DateTimeOffset.Parse(root.GetProperty("created_at").GetString()!, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                label));
        }
        return tickets;
    }

    private sealed record DemoTicket(string ExternalId, string Subject, string Body, string CustomerEmail,
        DateTimeOffset CreatedAt, DemoLabel Label);

    private sealed record DemoLabel(string Split, string ExpectedCategory, string ExpectedOutcome,
        string[] ExpectedTools, string[] ForbiddenTools, bool ExpectedApproval, string Notes);
}
