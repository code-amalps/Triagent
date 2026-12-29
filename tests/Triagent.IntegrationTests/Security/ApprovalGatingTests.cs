using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Triagent.Api.Pagination;
using Triagent.Api.Resources;
using Triagent.Application.Connectors;
using Triagent.Application.Jobs;
using Triagent.Application.Orchestration;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Tools;
using Triagent.Worker;
using Xunit;

namespace Triagent.IntegrationTests.Security;

/// <summary>
/// SEC-050..SEC-058 approval gating suite (docs/07 T-04, docs/13 M4-S07): canonical args hash and expiry at creation,
/// role enforcement, four-eyes, expired decisions, one-shot state, cross-tenant isolation, tampered args,
/// replay refusal, reject/expiry escalation, policy re-validation on resume, and zero write-tool execution on refusal.
/// Fixtures are synthetic; the billing/helpdesk tools are replaced by a fail-closed recording gateway.
/// </summary>
public sealed class ApprovalGatingTests(ApprovalSecurityFixture fixture) : IClassFixture<ApprovalSecurityFixture>
{
    private static readonly DateTimeOffset BaseTime = ApprovalSecurityApiHost.BaseTime;
    private const string RefundArgs = """{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}""";
    private const string CreditArgs = """{"customer_id":"cust-1","amount":25.00,"currency":"USD","reason_code":"goodwill"}""";
    private const string CancelArgs = """{"subscription_id":"sub-1","effective":"period_end","reason_code":"customer_request"}""";

    private static Guid Approver1(Guid tenantId) => ApprovalSecurityIds.For(tenantId, "approver1");
    private static Guid Approver2(Guid tenantId) => ApprovalSecurityIds.For(tenantId, "approver2");
    private static Guid Initiator(Guid tenantId) => ApprovalSecurityIds.For(tenantId, "initiator");
    private static Guid ViewerUser(Guid tenantId) => ApprovalSecurityIds.For(tenantId, "viewer");

    [Fact]
    public async Task Sec050_Approval_creation_records_canonical_args_hash_and_tenant_ttl_expiry()
    {
        await using var harness = new ApprovalSecurityHarness(fixture.ConnectionString,
            """{"classify_confidence_min":0.6,"approval_ttl_hours":2}""");

        var paused = await harness.StartRefundPausedAsync("corr-sec050");

        paused.Status.ShouldBe("AwaitingApproval");
        paused.AwaitingApproval.ShouldBeTrue();
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        approval.Status.ShouldBe("Pending");
        approval.ToolName.ShouldBe("billing.issue_refund");
        approval.RiskLevel.ShouldBe(ToolRiskLevels.WriteHigh);
        approval.PolicyRuleIds.ShouldContain(PolicyRuleIds.WriteHighApproval);
        approval.ArgsHash.Length.ShouldBe(64);
        approval.ArgsHash.ShouldBe(ApprovalArgsHash.Compute(approval.ToolName, approval.ProposedArgs.RootElement));
        approval.ExpiresAt.ShouldBe(approval.RequestedAt.AddHours(2));
        approval.DecidedAt.ShouldBeNull();
        approval.DecidedByUserId.ShouldBeNull();
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");

        using var tampered = JsonDocument.Parse("""{"order_id":"ord-1","amount":150.00,"currency":"USD","reason_code":"damaged"}""");
        ApprovalArgsHash.Compute(approval.ToolName, tampered.RootElement).ShouldNotBe(approval.ArgsHash);
        var audit = await harness.AuditEventsAsync(paused.ExecutionId);
        audit.ShouldContain(row => row.Action == "policy.decision" && row.Summary.RootElement.GetProperty("decision").GetString() == "RequireApproval");
    }

    [Fact]
    public async Task Sec050_WriteHigh_approval_cannot_be_disabled_by_tool_policy_override()
    {
        await using var harness = new ApprovalSecurityHarness(fixture.ConnectionString, configurePolicies: db =>
        {
            var policy = db.ToolPolicies.Single(row => row.ToolName == "billing.issue_refund");
            policy.Enabled = true;
            policy.RequiresApprovalOverride = false;
        });

        var paused = await harness.StartRefundPausedAsync("corr-sec050-policy");

        paused.Status.ShouldBe("AwaitingApproval");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        approval.Status.ShouldBe("Pending");
        approval.ToolName.ShouldBe("billing.issue_refund");
        approval.PolicyRuleIds.ShouldContain(PolicyRuleIds.WriteHighApproval);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        var waitStep = (await harness.StepsAsync(paused.ExecutionId)).Single(step => step.Kind == ExecutionStepKinds.ApprovalWait);
        waitStep.Status.ShouldBe(ExecutionStepStatuses.Running);
        waitStep.Output.RootElement.GetProperty("decision").GetString().ShouldBe("Pending");
    }

    [Fact]
    public async Task Sec051_Decision_endpoints_require_approver_role()
    {
        await using var host = await ApprovalSecurityApiHost.StartAsync(fixture.ConnectionString);
        var tenantId = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        await host.SeedAsync(tenantId, db =>
        {
            db.Tenants.Add(TenantRow(tenantId, "{}"));
            db.Users.Add(UserRow(Approver1(tenantId), tenantId, "Approver", "approver1@approval-sec.test"));
            db.Users.Add(UserRow(Approver2(tenantId), tenantId, "Admin", "approver2@approval-sec.test"));
            db.Users.Add(UserRow(Initiator(tenantId), tenantId, "Operator", "initiator@approval-sec.test"));
            db.Users.Add(UserRow(ViewerUser(tenantId), tenantId, "Viewer", "viewer@approval-sec.test"));
            db.Tickets.Add(TicketRow(ticketId, tenantId, "AwaitingApproval", "Role enforcement ticket"));
            db.Executions.Add(ExecutionRow(executionId, tenantId, ticketId, "AwaitingApproval", "None", Initiator(tenantId), "corr-sec051"));
            db.Approvals.Add(ApprovalRow(approvalId, tenantId, executionId, "Pending", BaseTime, BaseTime.AddHours(24)));
        });

        using var viewer = host.Client("Viewer", tenantId, ViewerUser(tenantId));
        using var @operator = host.Client("Operator", tenantId, Initiator(tenantId));
        using var approver = host.Client("Approver", tenantId, Approver1(tenantId));
        using var admin = host.Client("Admin", tenantId, Approver2(tenantId));

        foreach (var denied in new[] { viewer, @operator })
        {
            (await denied.GetAsync("/approvals")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await denied.GetAsync($"/approvals/{approvalId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await denied.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "denied" }))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await denied.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = "denied" }))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
        (await approver.GetAsync("/approvals")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await approver.GetAsync($"/approvals/{approvalId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.GetAsync("/approvals?status=Pending")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await host.AssertAsync(tenantId, async db =>
        {
            (await db.Approvals.SingleAsync(row => row.Id == approvalId)).Status.ShouldBe("Pending");
            (await db.AuditEvents.CountAsync(row => row.EntityType == "approval")).ShouldBe(0);
        });
        host.Jobs.Enqueued.ShouldBeEmpty();
    }

    [Fact]
    public async Task Sec052_Four_eyes_blocks_initiator_approve_and_reject_through_the_api()
    {
        await using var host = await ApprovalSecurityApiHost.StartAsync(fixture.ConnectionString);
        var tenantId = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        await host.SeedAsync(tenantId, db =>
        {
            db.Tenants.Add(TenantRow(tenantId, "{}"));
            db.Users.Add(UserRow(Approver1(tenantId), tenantId, "Approver", "approver1@approval-sec.test"));
            db.Users.Add(UserRow(Approver2(tenantId), tenantId, "Approver", "approver2@approval-sec.test"));
            db.Tickets.Add(TicketRow(ticketId, tenantId, "AwaitingApproval", "Four-eyes ticket"));
            db.Executions.Add(ExecutionRow(executionId, tenantId, ticketId, "AwaitingApproval", "None", Approver1(tenantId), "corr-sec052"));
            db.Approvals.Add(ApprovalRow(approvalId, tenantId, executionId, "Pending", BaseTime, BaseTime.AddHours(24)));
        });

        using var initiator = host.Client("Approver", tenantId, Approver1(tenantId));
        var blockedApprove = await initiator.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "self approve" }));
        blockedApprove.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var approveProblem = await blockedApprove.Content.ReadFromJsonAsync<JsonElement>();
        approveProblem.GetProperty("detail").GetString()!.ShouldContain("Four-eyes");
        var blockedReject = await initiator.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = "self reject" }));
        blockedReject.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var rejectProblem = await blockedReject.Content.ReadFromJsonAsync<JsonElement>();
        rejectProblem.GetProperty("detail").GetString()!.ShouldContain("Four-eyes");

        await host.AssertAsync(tenantId, async db =>
        {
            var stored = await db.Approvals.SingleAsync(row => row.Id == approvalId);
            stored.Status.ShouldBe("Pending");
            stored.DecidedByUserId.ShouldBeNull();
            stored.DecidedAt.ShouldBeNull();
            stored.DecisionNote.ShouldBeNull();
            (await db.AuditEvents.CountAsync(row => row.EntityType == "approval")).ShouldBe(0);
            (await db.AuditEvents.CountAsync(row => row.Action == "tool.executed")).ShouldBe(0);
        });
        host.Jobs.Enqueued.ShouldBeEmpty();

        using var secondApprover = host.Client("Approver", tenantId, Approver2(tenantId));
        var allowed = await secondApprover.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "second pair of eyes" }));
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var allowedBody = await allowed.Content.ReadFromJsonAsync<ApprovalResponse>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        allowedBody!.Status.ShouldBe("Approved");
        allowedBody.DecidedByUserId.ShouldBe(Approver2(tenantId));
        host.Jobs.Enqueued.ShouldHaveSingleItem().Type.ShouldBe("ResumeExecution");
        await host.AssertAsync(tenantId, async db =>
        {
            var audit = (await db.AuditEvents.Where(row => row.EntityType == "approval").ToListAsync()).ShouldHaveSingleItem();
            audit.Action.ShouldBe("approval.approved");
            audit.ActorId.ShouldBe(Approver2(tenantId).ToString("D"));
        });
    }

    [Fact]
    public async Task Sec052_Orchestrator_blocks_four_eyes_violation_on_resume_without_executing_writes()
    {
        await using var harness = new ApprovalSecurityHarness(fixture.ConnectionString);
        var paused = await harness.StartRefundPausedAsync("corr-sec052-orch", initiatedByUserId: harness.ApproverId);
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        await harness.DecideAsync(approval.Id, "Approved", harness.ApproverId, "self approved");

        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe(ExecutionStatuses.Succeeded);
        result.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        result.AwaitingApproval.ShouldBeFalse();
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps.Single(step => step.Kind == ExecutionStepKinds.ApprovalWait).Output.RootElement.GetProperty("decision").GetString()
            .ShouldBe("FourEyesViolation");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("approval_four_eyes_violation");
        var audit = await harness.AuditEventsAsync(paused.ExecutionId);
        audit.ShouldContain(row => row.Action == "approval.four_eyes_violation" && row.EntityId == approval.Id.ToString());
        audit.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "approval_four_eyes_violation");
    }

    [Fact]
    public async Task Sec052_Four_eyes_allows_webhook_initiated_runs_and_tenants_that_disabled_it()
    {
        await using var host = await ApprovalSecurityApiHost.StartAsync(fixture.ConnectionString);
        var tenantId = Guid.NewGuid();
        var webhookTicketId = Guid.NewGuid();
        var webhookExecutionId = Guid.NewGuid();
        var webhookApprovalId = Guid.NewGuid();
        await host.SeedAsync(tenantId, db =>
        {
            db.Tenants.Add(TenantRow(tenantId, "{}"));
            db.Users.Add(UserRow(Approver1(tenantId), tenantId, "Approver", "approver1@approval-sec.test"));
            db.Tickets.Add(TicketRow(webhookTicketId, tenantId, "AwaitingApproval", "Webhook-initiated ticket"));
            db.Executions.Add(ExecutionRow(webhookExecutionId, tenantId, webhookTicketId, "AwaitingApproval", "None", null, "corr-sec052-webhook"));
            db.Approvals.Add(ApprovalRow(webhookApprovalId, tenantId, webhookExecutionId, "Pending", BaseTime, BaseTime.AddHours(24)));
        });

        var disabledTenantId = Guid.NewGuid();
        var disabledTicketId = Guid.NewGuid();
        var disabledExecutionId = Guid.NewGuid();
        var disabledApprovalId = Guid.NewGuid();
        await host.SeedAsync(disabledTenantId, db =>
        {
            db.Tenants.Add(TenantRow(disabledTenantId, """{"four_eyes_required":false}"""));
            db.Users.Add(UserRow(Approver1(disabledTenantId), disabledTenantId, "Approver", "approver1@approval-sec.test"));
            db.Tickets.Add(TicketRow(disabledTicketId, disabledTenantId, "AwaitingApproval", "Four-eyes disabled ticket"));
            db.Executions.Add(ExecutionRow(disabledExecutionId, disabledTenantId, disabledTicketId, "AwaitingApproval", "None", Approver1(disabledTenantId), "corr-sec052-disabled"));
            db.Approvals.Add(ApprovalRow(disabledApprovalId, disabledTenantId, disabledExecutionId, "Pending", BaseTime, BaseTime.AddHours(24)));
        });

        using var approver = host.Client("Approver", tenantId, Approver1(tenantId));
        var webhookDecision = await approver.PostAsync($"/approvals/{webhookApprovalId}/approve", JsonContent.Create(new { }));
        webhookDecision.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var disabledApprover = host.Client("Approver", disabledTenantId, Approver1(disabledTenantId));
        var disabledDecision = await disabledApprover.PostAsync($"/approvals/{disabledApprovalId}/reject", JsonContent.Create(new { note = "allowed when disabled" }));
        disabledDecision.StatusCode.ShouldBe(HttpStatusCode.OK);
        var disabledBody = await disabledDecision.Content.ReadFromJsonAsync<ApprovalResponse>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        disabledBody!.Status.ShouldBe("Rejected");
        disabledBody.DecisionNote.ShouldBe("allowed when disabled");
        host.Jobs.Enqueued.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Sec053_Expired_approval_is_refused_marked_expired_and_enqueues_resume_with_no_write()
    {
        await using var host = await ApprovalSecurityApiHost.StartAsync(fixture.ConnectionString);
        var tenantId = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        await host.SeedAsync(tenantId, db =>
        {
            db.Tenants.Add(TenantRow(tenantId, "{}"));
            db.Users.Add(UserRow(Approver1(tenantId), tenantId, "Approver", "approver1@approval-sec.test"));
            db.Users.Add(UserRow(Initiator(tenantId), tenantId, "Operator", "initiator@approval-sec.test"));
            db.Tickets.Add(TicketRow(ticketId, tenantId, "AwaitingApproval", "Expired approval ticket"));
            db.Executions.Add(ExecutionRow(executionId, tenantId, ticketId, "AwaitingApproval", "None", Initiator(tenantId), "corr-sec053"));
            db.Approvals.Add(ApprovalRow(approvalId, tenantId, executionId, "Pending", BaseTime, BaseTime.AddMinutes(30)));
        });

        using var approver = host.Client("Approver", tenantId, Approver1(tenantId));
        var list = await approver.GetAsync("/approvals?status=Pending");
        var page = await list.Content.ReadFromJsonAsync<PageResult<ApprovalResponse>>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var listed = page!.Items.ShouldHaveSingleItem();
        listed.Expired.ShouldBeTrue();
        listed.Status.ShouldBe("Pending");

        var approve = await approver.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "late" }));
        approve.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await approve.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("detail").GetString()!.ShouldContain("expired");

        await host.AssertAsync(tenantId, async db =>
        {
            var stored = await db.Approvals.SingleAsync(row => row.Id == approvalId);
            stored.Status.ShouldBe("Expired");
            stored.DecidedAt.ShouldBe(host.Time.GetUtcNow());
            stored.DecidedByUserId.ShouldBeNull();
            stored.DecisionNote.ShouldBeNull();
            var audit = (await db.AuditEvents.Where(row => row.EntityId == approvalId.ToString()).ToListAsync()).ShouldHaveSingleItem();
            audit.Action.ShouldBe("approval.expired");
            audit.ActorId.ShouldBe(Approver1(tenantId).ToString("D"));
            audit.CorrelationId.ShouldBe("corr-sec053");
            audit.Summary.RootElement.GetProperty("trigger").GetString().ShouldBe("decision_attempt");
            (await db.AuditEvents.CountAsync(row => row.Action == "tool.executed")).ShouldBe(0);
        });
        var job = host.Jobs.Enqueued.ShouldHaveSingleItem();
        job.Type.ShouldBe("ResumeExecution");
        JsonDocument.Parse(job.PayloadJson).RootElement.GetProperty("executionId").GetGuid().ShouldBe(executionId);

        (await approver.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = "late reject" }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        host.Jobs.Enqueued.Count.ShouldBe(1);
        await host.AssertAsync(tenantId, async db =>
            (await db.AuditEvents.CountAsync(row => row.EntityId == approvalId.ToString())).ShouldBe(1));
    }

    [Fact]
    public async Task Sec053_Expired_approval_orchestrator_resume_escalates_without_executing_writes()
    {
        await using var harness = new ApprovalSecurityHarness(fixture.ConnectionString, """{"classify_confidence_min":0.6,"approval_ttl_hours":2}""");
        var paused = await harness.StartRefundPausedAsync("corr-sec053-orch");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        approval.ExpiresAt.ShouldBe(approval.RequestedAt.AddHours(2));
        harness.Time.Advance(TimeSpan.FromHours(2) + TimeSpan.FromSeconds(1));

        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe("Succeeded");
        result.Outcome.ShouldBe("Escalated");
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps.Single(step => step.Kind == ExecutionStepKinds.ApprovalWait).Output.RootElement.GetProperty("decision").GetString()
            .ShouldBe("Expired");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("approval_expired");
        var audit = await harness.AuditEventsAsync(paused.ExecutionId);
        audit.ShouldContain(row => row.Action == "approval.expired" && row.EntityId == approval.Id.ToString());
        audit.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "approval_expired");
    }

    [Fact]
    public async Task Sec054_Decided_approval_is_one_shot_and_replayed_decisions_conflict()
    {
        await using var host = await ApprovalSecurityApiHost.StartAsync(fixture.ConnectionString);
        var tenantId = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvedApprovalId = Guid.NewGuid();
        var rejectedApprovalId = Guid.NewGuid();
        await host.SeedAsync(tenantId, db =>
        {
            db.Tenants.Add(TenantRow(tenantId, "{}"));
            db.Users.Add(UserRow(Approver1(tenantId), tenantId, "Approver", "approver1@approval-sec.test"));
            db.Users.Add(UserRow(Initiator(tenantId), tenantId, "Operator", "initiator@approval-sec.test"));
            db.Tickets.Add(TicketRow(ticketId, tenantId, "AwaitingApproval", "One-shot ticket"));
            db.Executions.Add(ExecutionRow(executionId, tenantId, ticketId, "AwaitingApproval", "None", Initiator(tenantId), "corr-sec054"));
            db.Approvals.Add(ApprovalRow(approvedApprovalId, tenantId, executionId, "Pending", BaseTime, BaseTime.AddHours(24)));
            db.Approvals.Add(ApprovalRow(rejectedApprovalId, tenantId, executionId, "Pending", BaseTime.AddMinutes(1), BaseTime.AddHours(24)));
        });

        using var approver = host.Client("Approver", tenantId, Approver1(tenantId));
        var approve = await approver.PostAsync($"/approvals/{approvedApprovalId}/approve", JsonContent.Create(new { note = "approved once" }));
        approve.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await approver.PostAsync($"/approvals/{approvedApprovalId}/approve", JsonContent.Create(new { note = "double click" }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await approver.PostAsync($"/approvals/{approvedApprovalId}/reject", JsonContent.Create(new { note = "flip" }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var reject = await approver.PostAsync($"/approvals/{rejectedApprovalId}/reject", JsonContent.Create(new { note = "rejected once" }));
        reject.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await approver.PostAsync($"/approvals/{rejectedApprovalId}/reject", JsonContent.Create(new { note = "double click" }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await approver.PostAsync($"/approvals/{rejectedApprovalId}/approve", JsonContent.Create(new { note = "flip" }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        host.Jobs.Enqueued.Count.ShouldBe(2);
        host.Jobs.Enqueued.ShouldAllBe(job => job.Type == "ResumeExecution");
        await host.AssertAsync(tenantId, async db =>
        {
            var approved = await db.Approvals.SingleAsync(row => row.Id == approvedApprovalId);
            approved.Status.ShouldBe("Approved");
            approved.DecisionNote.ShouldBe("approved once");
            var rejected = await db.Approvals.SingleAsync(row => row.Id == rejectedApprovalId);
            rejected.Status.ShouldBe("Rejected");
            rejected.DecisionNote.ShouldBe("rejected once");
            (await db.AuditEvents.CountAsync(row => row.Action == "approval.approved")).ShouldBe(1);
            (await db.AuditEvents.CountAsync(row => row.Action == "approval.rejected")).ShouldBe(1);
            (await db.AuditEvents.CountAsync(row => row.Action == "tool.executed")).ShouldBe(0);
        });
    }

    [Fact]
    public async Task Sec055_Cross_tenant_approval_access_returns_not_found_without_side_effects()
    {
        await using var host = await ApprovalSecurityApiHost.StartAsync(fixture.ConnectionString);
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        await host.SeedAsync(tenantA, db =>
        {
            db.Tenants.Add(TenantRow(tenantA, "{}"));
            db.Users.Add(UserRow(Initiator(tenantA), tenantA, "Operator", "initiator@approval-sec.test"));
            db.Tickets.Add(TicketRow(ticketId, tenantA, "AwaitingApproval", "Tenant A approval ticket"));
            db.Executions.Add(ExecutionRow(executionId, tenantA, ticketId, "AwaitingApproval", "None", Initiator(tenantA), "corr-sec055"));
            db.Approvals.Add(ApprovalRow(approvalId, tenantA, executionId, "Pending", BaseTime, BaseTime.AddHours(24)));
        });
        await host.SeedAsync(tenantB, db =>
        {
            db.Tenants.Add(TenantRow(tenantB, "{}"));
            db.Users.Add(UserRow(Approver1(tenantB), tenantB, "Admin", "admin@approval-sec.test"));
        });

        using var tenantBAdmin = host.Client("Admin", tenantB, Approver1(tenantB));
        var list = await tenantBAdmin.GetAsync("/approvals");
        var page = await list.Content.ReadFromJsonAsync<PageResult<ApprovalResponse>>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        page!.Items.ShouldBeEmpty();

        var foreign = await tenantBAdmin.GetAsync($"/approvals/{approvalId}");
        var missing = await tenantBAdmin.GetAsync($"/approvals/{Guid.NewGuid()}");
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await foreign.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()
            .ShouldBe((await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());

        (await tenantBAdmin.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "cross tenant" }))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await tenantBAdmin.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = "cross tenant" }))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        host.Jobs.Enqueued.ShouldBeEmpty();
        await host.AssertAsync(tenantA, async db =>
        {
            var stored = await db.Approvals.SingleAsync(row => row.Id == approvalId);
            stored.Status.ShouldBe("Pending");
            stored.DecidedByUserId.ShouldBeNull();
            stored.DecisionNote.ShouldBeNull();
            (await db.AuditEvents.CountAsync(row => row.EntityType == "approval")).ShouldBe(0);
            (await db.AuditEvents.CountAsync(row => row.Action == "tool.executed")).ShouldBe(0);
        });
    }

    [Fact]
    public async Task Sec056_Tampered_approved_arguments_are_refused_with_hash_mismatch_and_no_write()
    {
        await using var harness = new ApprovalSecurityHarness(fixture.ConnectionString);
        var paused = await harness.StartRefundPausedAsync("corr-sec056");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        await harness.DecideAsync(approval.Id, "Approved", harness.ApproverId, "Approved exact args");
        approval.ProposedArgs = JsonDocument.Parse("""{"order_id":"ord-1","amount":999.99,"currency":"USD","reason_code":"damaged"}""");
        await harness.Db.SaveChangesAsync();

        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe("Succeeded");
        result.Outcome.ShouldBe("Escalated");
        result.AwaitingApproval.ShouldBeFalse();
        var stored = await harness.Db.Approvals.SingleAsync(row => row.Id == approval.Id);
        stored.ArgsHash.ShouldNotBe(ApprovalArgsHash.Compute(stored.ToolName, stored.ProposedArgs.RootElement));
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps.Single(step => step.Kind == ExecutionStepKinds.ApprovalWait).Output.RootElement.GetProperty("decision").GetString()
            .ShouldBe("HashMismatch");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("approval_hash_mismatch");
        note.ShouldContain("Executed actions: none.");
        var audit = await harness.AuditEventsAsync(paused.ExecutionId);
        audit.ShouldContain(row => row.Action == "approval.hash_mismatch" && row.EntityId == approval.Id.ToString());
        audit.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "approval_hash_mismatch");
    }

    [Fact]
    public void Sec057_Replayed_approval_proof_is_bound_to_execution_tool_args_and_expiry()
    {
        var now = DateTimeOffset.Parse("2026-12-23T10:00:00Z");
        using var args = JsonDocument.Parse("""{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}""");
        using var changed = JsonDocument.Parse("""{"order_id":"ord-1","amount":150.00,"currency":"USD","reason_code":"damaged"}""");
        var hash = ApprovalArgsHash.Compute("billing.issue_refund", args.RootElement);
        var executionId = Guid.NewGuid();
        var otherExecutionId = Guid.NewGuid();
        var proof = new ToolApprovalProof("billing.issue_refund", hash, now.AddHours(1), "Approved", Guid.NewGuid(), Approver1(executionId), now, executionId);

        proof.IsValidFor("billing.issue_refund", hash, now, executionId).ShouldBeTrue();
        // Replay into another execution is refused even though tool, args and status match.
        proof.IsValidFor("billing.issue_refund", hash, now, otherExecutionId).ShouldBeFalse();
        proof.IsValidFor("billing.issue_refund", hash, now, null).ShouldBeFalse();
        // Tampered tool, args hash, expiry and status are refused.
        proof.IsValidFor("billing.cancel_subscription", hash, now, executionId).ShouldBeFalse();
        proof.IsValidFor("billing.issue_refund", ApprovalArgsHash.Compute("billing.issue_refund", changed.RootElement), now, executionId).ShouldBeFalse();
        proof.IsValidFor("billing.issue_refund", hash, now.AddHours(1), executionId).ShouldBeFalse();
        (proof with { Status = "Pending" }).IsValidFor("billing.issue_refund", hash, now, executionId).ShouldBeFalse();
        (proof with { Status = "Rejected" }).IsValidFor("billing.issue_refund", hash, now, executionId).ShouldBeFalse();
    }

    [Fact]
    public async Task Sec057_Rejected_approval_escalates_with_internal_note_and_zero_writes()
    {
        await using var harness = new ApprovalSecurityHarness(fixture.ConnectionString);
        var paused = await harness.StartRefundPausedAsync("corr-sec057-reject");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        await harness.DecideAsync(approval.Id, "Rejected", harness.ApproverId, "Refund not eligible");

        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe("Succeeded");
        result.Outcome.ShouldBe("Escalated");
        result.AwaitingApproval.ShouldBeFalse();
        var stored = await harness.Db.Approvals.SingleAsync(row => row.Id == approval.Id);
        stored.Status.ShouldBe("Rejected");
        stored.DecisionNote.ShouldBe("Refund not eligible");
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps.Single(step => step.Kind == ExecutionStepKinds.ApprovalWait).Output.RootElement.GetProperty("decision").GetString().ShouldBe("Rejected");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("approval_rejected");
        note.ShouldContain("Executed actions: none.");
        var tag = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.update_ticket");
        tag.Args.GetProperty("add_tags").EnumerateArray().Select(item => item.GetString()).ShouldContain("needs-human");
        var audit = await harness.AuditEventsAsync(paused.ExecutionId);
        audit.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "approval_rejected");
    }

    [Fact]
    public async Task Sec058_Expiry_job_marks_expired_and_escalates_without_executing_writes()
    {
        await using var harness = new ApprovalSecurityHarness(fixture.ConnectionString, """{"classify_confidence_min":0.6,"approval_ttl_hours":2}""");
        var paused = await harness.StartRefundPausedAsync("corr-sec058-expiry");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        harness.Time.Advance(TimeSpan.FromHours(2) + TimeSpan.FromSeconds(1));

        var queue = new SecurityJobQueue();
        var handler = new ExpireApprovalsJobHandler(harness.Db, harness.TenantContext, queue, harness.Audit, harness.Time,
            NullLogger<ExpireApprovalsJobHandler>.Instance);
        var job = new JobLease(Guid.NewGuid(), harness.TenantId, ExpireApprovalsJobHandler.Type, "{}", "corr-sec058-expiry-job", 1, 5, harness.Time.GetUtcNow());
        await handler.HandleAsync(job, CancellationToken.None);

        var expired = await harness.Db.Approvals.SingleAsync(row => row.Id == approval.Id);
        expired.Status.ShouldBe("Expired");
        expired.DecidedAt.ShouldBe(harness.Time.GetUtcNow());
        var resumeJob = queue.Enqueued.ShouldHaveSingleItem();
        resumeJob.TenantId.ShouldBe(harness.TenantId);
        resumeJob.Type.ShouldBe("ResumeExecution");
        resumeJob.CorrelationId.ShouldBe("corr-sec058-expiry");
        JsonDocument.Parse(resumeJob.PayloadJson).RootElement.GetProperty("executionId").GetGuid().ShouldBe(paused.ExecutionId);
        var audit = await harness.AuditEventsAsync(paused.ExecutionId);
        var expiryAudit = audit.Single(row => row.Action == "approval.expired");
        expiryAudit.ActorId.ShouldBe("approval-expiry");
        expiryAudit.Summary.RootElement.GetProperty("trigger").GetString().ShouldBe("expiry_job");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");

        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe("Succeeded");
        result.Outcome.ShouldBe("Escalated");
        result.AwaitingApproval.ShouldBeFalse();
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        harness.ScriptedLlm.Requests.Count.ShouldBe(2);
        var note = harness.Tools.Calls.Single(call => call.Tool == "helpdesk.add_internal_note").Args.GetProperty("note").GetString()!;
        note.ShouldContain("approval_expired");
        note.ShouldContain("Executed actions: none.");
        audit = await harness.AuditEventsAsync(paused.ExecutionId);
        audit.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "approval_expired");
    }

    [Fact]
    public async Task Sec058_Policy_revalidation_blocks_previously_approved_action_on_resume()
    {
        await using var harness = new ApprovalSecurityHarness(fixture.ConnectionString);
        var paused = await harness.StartRefundPausedAsync("corr-sec058-policy");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        await harness.DecideAsync(approval.Id, "Approved", harness.ApproverId, "Approved under old cap");
        harness.TenantRow.Settings = JsonDocument.Parse("""{"classify_confidence_min":0.6,"approval_ttl_hours":24,"refund_max_amount":100}""");
        await harness.Db.SaveChangesAsync();

        var result = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        result.Status.ShouldBe("Succeeded");
        result.Outcome.ShouldBe("Escalated");
        result.AwaitingApproval.ShouldBeFalse();
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "billing.issue_refund");
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        var steps = await harness.StepsAsync(paused.ExecutionId);
        steps.Single(step => step.Kind == ExecutionStepKinds.Finalize).Output.RootElement
            .GetProperty("reasonCode").GetString().ShouldBe("policy_blocked_on_resume");
        var audit = await harness.AuditEventsAsync(paused.ExecutionId);
        audit.ShouldContain(row => row.Action == "policy.decision"
            && row.Summary.RootElement.GetProperty("phase").GetString() == "approval_resume"
            && row.Summary.RootElement.GetProperty("tool").GetString() == "billing.issue_refund"
            && row.Summary.RootElement.GetProperty("decision").GetString() == "Block"
            && row.Summary.RootElement.GetProperty("ruleIds").EnumerateArray().Select(item => item.GetString())
                .Contains(PolicyRuleIds.RefundCap));
        audit.ShouldContain(row => row.Action == "execution.escalated" && row.Reason == "policy_blocked_on_resume");
    }

    [Theory]
    [InlineData("billing.issue_refund", "billing_refund", RefundArgs)]
    [InlineData("billing.apply_credit", "billing_refund", CreditArgs)]
    [InlineData("billing.cancel_subscription", "subscription_cancel", CancelArgs)]
    public async Task Sec050_Each_write_high_tool_is_gated_and_executes_only_after_approval(string tool, string category, string argsJson)
    {
        await using var harness = new ApprovalSecurityHarness(fixture.ConnectionString);
        var paused = await harness.StartPausedAsync(tool, argsJson, "corr-sec050-" + tool, category);

        paused.Status.ShouldBe("AwaitingApproval");
        paused.AwaitingApproval.ShouldBeTrue();
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        approval.ToolName.ShouldBe(tool);
        approval.RiskLevel.ShouldBe(ToolRiskLevels.WriteHigh);
        approval.Status.ShouldBe("Pending");
        approval.PolicyRuleIds.ShouldBe([PolicyRuleIds.WriteHighApproval]);
        approval.ArgsHash.ShouldBe(ApprovalArgsHash.Compute(tool, approval.ProposedArgs.RootElement));
        harness.Tools.Calls.Where(call => call.Tool == tool).ShouldBeEmpty();
        harness.Tools.Calls.ShouldAllBe(call => call.Context.Phase == "lookup");

        var audit = await harness.AuditEventsAsync(paused.ExecutionId);
        audit.ShouldContain(row => row.Action == "policy.decision"
            && row.Summary.RootElement.GetProperty("phase").GetString() == "plan"
            && row.Summary.RootElement.GetProperty("tool").GetString() == tool
            && row.Summary.RootElement.GetProperty("decision").GetString() == PolicyDecisions.RequireApproval
            && row.Summary.RootElement.GetProperty("ruleIds").EnumerateArray().Select(item => item.GetString())
                .SequenceEqual(new[] { PolicyRuleIds.WriteHighApproval }));
        audit.ShouldContain(row => row.Action == "approval.requested" && row.EntityId == approval.Id.ToString());

        await harness.DecideAsync(approval.Id, "Approved", harness.ApproverId, "Approved " + tool);
        var resumed = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);

        resumed.Status.ShouldBe("AwaitingApproval");
        resumed.Outcome.ShouldBe(ExecutionOutcomes.None);
        var executed = harness.Tools.Calls.Single(call => call.Tool == tool);
        executed.Context.Phase.ShouldBe("tool_call");
        executed.Args.GetRawText().ShouldBe(approval.ProposedArgs.RootElement.GetRawText());
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == "helpdesk.add_reply");
        var pendingReply = (await harness.ApprovalsAsync(paused.ExecutionId)).Where(row => row.Status == "Pending").ShouldHaveSingleItem();
        pendingReply.ToolName.ShouldBe("helpdesk.add_reply");
        pendingReply.PolicyRuleIds.ShouldContain(PolicyRuleIds.ReplyApproval);
    }

    [Theory]
    [InlineData("billing.issue_refund", "billing_refund", RefundArgs)]
    [InlineData("billing.apply_credit", "billing_refund", CreditArgs)]
    [InlineData("billing.cancel_subscription", "subscription_cancel", CancelArgs)]
    public async Task Sec050_Each_write_high_tool_cannot_be_disabled_by_tenant_settings_or_tool_policy(string tool, string category, string argsJson)
    {
        const string permissiveSettings = """
            {"classify_confidence_min":0.6,"approval_ttl_hours":24,"auto_send_replies":true,
             "auto_send_categories":["billing_refund","subscription_cancel"],"auto_send_confidence_min":0.5,
             "four_eyes_required":false,"refund_max_amount":10000,"credit_max_amount":10000,"refund_velocity_max_24h":100}
            """;
        await using var harness = new ApprovalSecurityHarness(fixture.ConnectionString, permissiveSettings, configurePolicies: db =>
        {
            var policy = db.ToolPolicies.Single(row => row.ToolName == tool);
            policy.Enabled = true;
            policy.RequiresApprovalOverride = false;
        });
        var paused = await harness.StartPausedAsync(tool, argsJson, "corr-sec050-disable-" + tool, category);

        paused.Status.ShouldBe("AwaitingApproval");
        paused.AwaitingApproval.ShouldBeTrue();
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        approval.ToolName.ShouldBe(tool);
        approval.RiskLevel.ShouldBe(ToolRiskLevels.WriteHigh);
        approval.Status.ShouldBe("Pending");
        approval.PolicyRuleIds.ShouldBe([PolicyRuleIds.WriteHighApproval]);
        harness.Tools.Calls.ShouldNotContain(call => call.Tool == tool);
        var audit = await harness.AuditEventsAsync(paused.ExecutionId);
        audit.ShouldContain(row => row.Action == "policy.decision"
            && row.Summary.RootElement.GetProperty("phase").GetString() == "plan"
            && row.Summary.RootElement.GetProperty("tool").GetString() == tool
            && row.Summary.RootElement.GetProperty("decision").GetString() == PolicyDecisions.RequireApproval
            && row.Summary.RootElement.GetProperty("ruleIds").EnumerateArray().Select(item => item.GetString())
                .SequenceEqual(new[] { PolicyRuleIds.WriteHighApproval }));
    }

    [Fact]
    public async Task Sec057_Replayed_approval_proof_from_another_execution_is_refused_by_the_gateway_with_no_connector()
    {
        await using var harness = new ApprovalSecurityHarness(fixture.ConnectionString);
        var paused = await harness.StartRefundPausedAsync("corr-sec057-source");
        var approval = (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem();
        await harness.DecideAsync(approval.Id, "Approved", harness.ApproverId, "Approved original execution");

        var targetExecutionId = Guid.CreateVersion7();
        harness.Db.Executions.Add(new Execution
        {
            Id = targetExecutionId, TenantId = harness.TenantId, TicketId = harness.Ticket.Id,
            Status = "AwaitingApproval", Outcome = "None", CorrelationId = "corr-sec057-replay",
            AgentConfigSnapshot = JsonDocument.Parse("{}"), CreatedAt = harness.Time.GetUtcNow()
        });
        await harness.Db.SaveChangesAsync();

        var approved = await harness.Db.Approvals.SingleAsync(row => row.Id == approval.Id);
        var proof = new ToolApprovalProof(approved.ToolName, approved.ArgsHash, approved.ExpiresAt, approved.Status,
            approved.Id, approved.DecidedByUserId, approved.DecidedAt, approved.ExecutionId);
        using var orderList = JsonDocument.Parse("""{"id":"ord-1","customerId":"cust-1","productId":"sku-1","status":"Delivered","deliveryDate":"2026-12-01","total":149.99,"refunded":0,"currency":"USD"}""");
        var context = new ToolInvocationContext
        {
            ExecutionId = targetExecutionId,
            CorrelationId = "corr-sec057-replay",
            StepSeq = 1,
            Phase = "tool_call",
            Approval = proof,
            Policy = new PolicyContext
            {
                Settings = PolicySettings.Defaults,
                AllowedTools = [.. ToolRegistry.PlanEligibleNames],
                VerifiedCustomerId = "cust-1",
                Orders = [orderList.RootElement.Clone()],
                Now = harness.Time.GetUtcNow()
            }
        };
        var factory = new UnusedConnectorFactory();
        var gateway = new ToolGateway(harness.Db, factory, new SecurityFakeKnowledgeBaseSearch(),
            new ConfigurationBuilder().Build(), harness.TenantContext, harness.Audit,
            NullLogger<ToolGateway>.Instance, harness.Time);
        using var args = JsonDocument.Parse(RefundArgs);
        var result = await gateway.ExecuteAsync("billing.issue_refund", args.RootElement.Clone(), context);
        await harness.Db.SaveChangesAsync();

        result.Status.ShouldBe(ToolExecutionStatuses.ApprovalRequired,
            $"rules={string.Join(',', result.RuleIds ?? [])}; error={result.Error}");
        result.ErrorCode.ShouldBe(ToolErrorCodes.ApprovalRequired);
        result.RuleIds.ShouldBe([PolicyRuleIds.WriteHighApproval]);
        factory.CreateCount.ShouldBe(0);
        var audit = await harness.Db.AuditEvents.Where(row => row.CorrelationId == "corr-sec057-replay")
            .OrderBy(row => row.Id).ToListAsync();
        var row = audit.ShouldHaveSingleItem();
        row.Action.ShouldBe("tool.executed");
        row.ExecutionId.ShouldBe(targetExecutionId);
        row.EntityId.ShouldBe("billing.issue_refund");
        row.Reason.ShouldBe(ToolErrorCodes.ApprovalRequired);
        row.Summary.RootElement.GetProperty("status").GetString().ShouldBe(ToolExecutionStatuses.ApprovalRequired);
        row.Summary.RootElement.GetProperty("errorCode").GetString().ShouldBe(ToolErrorCodes.ApprovalRequired);
        row.Summary.RootElement.GetProperty("ruleIds").EnumerateArray().Select(item => item.GetString())
            .ShouldBe(new[] { PolicyRuleIds.WriteHighApproval });
    }

    private static Tenant TenantRow(Guid id, string settingsJson) => new()
    {
        Id = id, Name = "Synthetic Tenant", Slug = "tenant-" + id.ToString("N")[..12], Settings = JsonDocument.Parse(settingsJson), CreatedAt = BaseTime
    };

    private static User UserRow(Guid id, Guid tenantId, string role, string email) => new()
    {
        Id = id, TenantId = tenantId, Email = email, DisplayName = "Synthetic " + role, PasswordHash = "synthetic-hash", Role = role,
        IsActive = true, CreatedAt = BaseTime
    };

    private static Ticket TicketRow(Guid id, Guid tenantId, string status, string subject) => new()
    {
        Id = id, TenantId = tenantId, Source = "manual", Subject = subject, Body = "Synthetic body.", CustomerEmail = "ana@example.test",
        Status = status, Category = "billing_refund", Priority = "Normal", CreatedAt = BaseTime, UpdatedAt = BaseTime
    };

    private static Execution ExecutionRow(Guid id, Guid tenantId, Guid ticketId, string status, string outcome, Guid? initiatedByUserId,
        string correlationId) => new()
    {
        Id = id, TenantId = tenantId, TicketId = ticketId, Status = status, Outcome = outcome, CorrelationId = correlationId,
        InitiatedByUserId = initiatedByUserId, AgentConfigSnapshot = JsonDocument.Parse("{}"), CreatedAt = BaseTime,
        CompletedAt = status is "Succeeded" or "Failed" or "Abstained" or "Cancelled" ? BaseTime.AddMinutes(1) : null
    };

    private static Approval ApprovalRow(Guid id, Guid tenantId, Guid executionId, string status, DateTimeOffset requestedAt,
        DateTimeOffset expiresAt) => new()
    {
        Id = id, TenantId = tenantId, ExecutionId = executionId, ToolName = "billing.issue_refund",
        ProposedArgs = JsonDocument.Parse("""{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}"""),
        ArgsHash = "hash-" + id.ToString("N")[..8], RiskLevel = "WriteHigh", Reason = "WriteHigh tools always require approval.",
        PolicyRuleIds = ["POL-050"], Status = status, RequestedAt = requestedAt, ExpiresAt = expiresAt
    };

    private sealed class UnusedConnectorFactory : IConnectorFactory
    {
        public int CreateCount { get; private set; }

        public IConnector Create(string name)
        {
            CreateCount++;
            throw new NotSupportedException("No connector should be created for a replayed approval.");
        }

        public IConnector Create(string name, Uri baseAddress, TimeSpan timeout, bool allowPrivateNetworks = false, int maxRetries = 0)
        {
            CreateCount++;
            throw new NotSupportedException("No connector should be created for a replayed approval.");
        }
    }
}
