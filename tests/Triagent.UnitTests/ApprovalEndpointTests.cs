using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shouldly;
using Triagent.Api.Authorization;
using Triagent.Api.Pagination;
using Triagent.Api.Resources;
using Triagent.Api.Tenancy;
using Triagent.Api.Validation;
using Triagent.Application.Auditing;
using Triagent.Application.Jobs;
using Triagent.Application.Orchestration;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ApprovalEndpointTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid OtherTenantId = Guid.Parse("66666666-2222-4333-8444-555555555555");
    private static readonly Guid OperatorId = Guid.Parse("77777777-2222-4333-8444-555555555555");
    private static readonly Guid ApproverId = Guid.Parse("88888888-2222-4333-8444-555555555555");
    private static readonly Guid Approver2Id = Guid.Parse("99999999-2222-4333-8444-555555555555");
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-12-23T10:00:00Z");

    [Fact]
    public async Task List_and_detail_are_approver_scoped_filtered_tenant_isolated_and_include_customer_context()
    {
        await using var host = await ApprovalApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var lookupStepId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var secondApprovalId = Guid.NewGuid();
        var foreignApprovalId = Guid.NewGuid();
        var foreignExecutionId = Guid.NewGuid();
        var foreignTicketId = Guid.NewGuid();
        var secondTicketId = Guid.NewGuid();
        var secondExecutionId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tenants.Add(Tenant(TenantId, "{}"));
            db.Tickets.Add(Ticket(ticketId, TenantId, "AwaitingApproval", "Refund request"));
            db.Executions.Add(Execution(executionId, TenantId, ticketId, "AwaitingApproval", "None", OperatorId, "corr-approval-a"));
            db.ExecutionSteps.Add(Step(lookupStepId, TenantId, executionId, 3, "Lookup", "Succeeded", """
                {"customerFound":true,"category":"billing_refund","customer":{"id":"cust-1","email":"ana@example.test"},
                 "orders":[{"id":"ord-1","status":"Delivered"}],"subscription":{"id":"sub-1","status":"active"}}
                """));
            db.Approvals.Add(Approval(approvalId, TenantId, executionId, lookupStepId, "Pending", BaseTime, BaseTime.AddHours(24)));
            db.Tickets.Add(Ticket(secondTicketId, TenantId, "AwaitingApproval", "Second ticket"));
            db.Executions.Add(Execution(secondExecutionId, TenantId, secondTicketId, "AwaitingApproval", "None", OperatorId, "corr-approval-b"));
            db.Approvals.Add(Approval(secondApprovalId, TenantId, secondExecutionId, null, "Approved", BaseTime.AddMinutes(30), BaseTime.AddHours(24)));
        });
        await host.SeedAsync(OtherTenantId, db =>
        {
            db.Tenants.Add(Tenant(OtherTenantId, "{}"));
            db.Tickets.Add(Ticket(foreignTicketId, OtherTenantId, "AwaitingApproval", "Foreign ticket"));
            db.Executions.Add(Execution(foreignExecutionId, OtherTenantId, foreignTicketId, "AwaitingApproval", "None", OperatorId, "corr-foreign"));
            db.Approvals.Add(Approval(foreignApprovalId, OtherTenantId, foreignExecutionId, null, "Pending", BaseTime, BaseTime.AddHours(24)));
        });

        using var viewer = host.Client("Viewer", TenantId);
        using var @operator = host.Client("Operator", TenantId);
        using var approver = host.Client("Approver", TenantId, ApproverId);
        using var admin = host.Client("Admin", TenantId, Approver2Id);
        using var foreignApprover = host.Client("Approver", OtherTenantId, ApproverId);

        foreach (var denied in new[] { viewer, @operator })
        {
            (await denied.GetAsync("/approvals")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await denied.GetAsync($"/approvals/{approvalId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await denied.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "nope" }))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await denied.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = "nope" }))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        var all = await approver.GetAsync("/approvals");
        all.StatusCode.ShouldBe(HttpStatusCode.OK);
        var allPage = await all.Content.ReadFromJsonAsync<PageResult<ApprovalResponse>>(WebJson);
        allPage!.Total.ShouldBe(2);
        allPage.Items.Select(item => item.Id).ShouldBe([secondApprovalId, approvalId]);
        allPage.Items[1].Status.ShouldBe("Pending");
        allPage.Items[1].Expired.ShouldBeFalse();
        allPage.Items[1].ProposedArgs.GetProperty("amount").GetDecimal().ShouldBe(149.99m);

        var pendingResponse = await approver.GetAsync("/approvals?status=Pending");
        pendingResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var pendingPage = await pendingResponse.Content.ReadFromJsonAsync<PageResult<ApprovalResponse>>(WebJson);
        pendingPage!.Total.ShouldBe(1);
        pendingPage.Items.ShouldHaveSingleItem().Id.ShouldBe(approvalId);

        var invalidFilter = await approver.GetAsync("/approvals?status=Bogus");
        invalidFilter.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var invalidProblem = await invalidFilter.Content.ReadFromJsonAsync<JsonElement>();
        invalidProblem.GetProperty("errors").TryGetProperty("filters", out _).ShouldBeTrue();

        var adminList = await admin.GetAsync("/approvals");
        adminList.StatusCode.ShouldBe(HttpStatusCode.OK);

        var detailResponse = await approver.GetAsync($"/approvals/{approvalId}");
        detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var detail = await detailResponse.Content.ReadFromJsonAsync<ApprovalDetailResponse>(WebJson);
        detail!.Id.ShouldBe(approvalId);
        detail.ExecutionId.ShouldBe(executionId);
        detail.ExecutionStatus.ShouldBe("AwaitingApproval");
        detail.ExecutionOutcome.ShouldBe("None");
        detail.ExecutionCorrelationId.ShouldBe("corr-approval-a");
        detail.InitiatedByUserId.ShouldBe(OperatorId);
        detail.TicketId.ShouldBe(ticketId);
        detail.TicketSubject.ShouldBe("Refund request");
        detail.TicketStatus.ShouldBe("AwaitingApproval");
        detail.TicketCustomerEmail.ShouldBe("ana@example.test");
        detail.CustomerContext.GetProperty("customerFound").GetBoolean().ShouldBeTrue();
        detail.CustomerContext.GetProperty("category").GetString().ShouldBe("billing_refund");
        detail.CustomerContext.GetProperty("customer").GetProperty("id").GetString().ShouldBe("cust-1");
        detail.CustomerContext.GetProperty("orders")[0].GetProperty("id").GetString().ShouldBe("ord-1");
        detail.CustomerContext.GetProperty("subscription").GetProperty("status").GetString().ShouldBe("active");

        var foreign = await approver.GetAsync($"/approvals/{foreignApprovalId}");
        var missing = await approver.GetAsync($"/approvals/{Guid.NewGuid()}");
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var foreignProblem = await foreign.Content.ReadFromJsonAsync<JsonElement>();
        var missingProblem = await missing.Content.ReadFromJsonAsync<JsonElement>();
        foreignProblem.GetProperty("detail").GetString().ShouldBe(missingProblem.GetProperty("detail").GetString());

        var foreignList = await foreignApprover.GetAsync("/approvals");
        var foreignPage = await foreignList.Content.ReadFromJsonAsync<PageResult<ApprovalResponse>>(WebJson);
        foreignPage!.Total.ShouldBe(1);
        foreignPage.Items.ShouldHaveSingleItem().Id.ShouldBe(foreignApprovalId);
        foreignPage.Items.ShouldNotContain(item => item.Id == approvalId);
    }

    [Fact]
    public async Task Approve_records_decision_audit_and_resume_job_and_rejects_replay()
    {
        await using var host = await ApprovalApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var overlongApprovalId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tenants.Add(Tenant(TenantId, "{}"));
            db.Tickets.Add(Ticket(ticketId, TenantId, "AwaitingApproval", "Refund request"));
            db.Executions.Add(Execution(executionId, TenantId, ticketId, "AwaitingApproval", "None", OperatorId, "corr-approve"));
            db.Approvals.Add(Approval(approvalId, TenantId, executionId, null, "Pending", BaseTime, BaseTime.AddHours(24)));
            db.Approvals.Add(Approval(overlongApprovalId, TenantId, executionId, null, "Pending", BaseTime.AddMinutes(1), BaseTime.AddHours(24)));
        });

        using var approver = host.Client("Approver", TenantId, ApproverId);
        var approve = await approver.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "  Looks good  " }));
        approve.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await approve.Content.ReadFromJsonAsync<ApprovalResponse>(WebJson);
        body!.Status.ShouldBe("Approved");
        body.DecisionNote.ShouldBe("Looks good");
        body.DecidedByUserId.ShouldBe(ApproverId);
        body.DecidedAt.ShouldBe(host.Time.GetUtcNow());
        body.Expired.ShouldBeFalse();

        await host.AssertAsync(TenantId, async db =>
        {
            var stored = await db.Approvals.SingleAsync(row => row.Id == approvalId);
            stored.Status.ShouldBe("Approved");
            stored.DecidedByUserId.ShouldBe(ApproverId);
            stored.DecidedAt.ShouldBe(host.Time.GetUtcNow());
            stored.DecisionNote.ShouldBe("Looks good");
            var audits = await db.AuditEvents.Where(row => row.EntityId == approvalId.ToString()).ToListAsync();
            var audit = audits.ShouldHaveSingleItem();
            audit.Action.ShouldBe("approval.approved");
            audit.ActorType.ShouldBe("User");
            audit.ActorId.ShouldBe(ApproverId.ToString("D"));
            audit.EntityType.ShouldBe("approval");
            audit.ExecutionId.ShouldBe(executionId);
            audit.CorrelationId.ShouldBe("corr-approve");
            audit.Summary.RootElement.GetProperty("decision").GetString().ShouldBe("Approved");
            audit.Summary.RootElement.GetProperty("notePresent").GetBoolean().ShouldBeTrue();
        });

        var job = host.Jobs.Enqueued.ShouldHaveSingleItem();
        job.TenantId.ShouldBe(TenantId);
        job.Type.ShouldBe("ResumeExecution");
        job.CorrelationId.ShouldBe("corr-approve");
        JsonDocument.Parse(job.PayloadJson).RootElement.GetProperty("executionId").GetGuid().ShouldBe(executionId);

        (await approver.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "again" }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await approver.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = "changed mind" }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        host.Jobs.Enqueued.Count.ShouldBe(1);
        await host.AssertAsync(TenantId, async db =>
        {
            (await db.AuditEvents.CountAsync(row => row.EntityId == approvalId.ToString())).ShouldBe(1);
            (await db.Approvals.SingleAsync(row => row.Id == approvalId)).Status.ShouldBe("Approved");
        });

        using var viewer = host.Client("Viewer", TenantId, ApproverId);
        using var @operator = host.Client("Operator", TenantId, ApproverId);
        foreach (var denied in new[] { viewer, @operator })
        {
            (await denied.PostAsync($"/approvals/{overlongApprovalId}/approve", JsonContent.Create(new { }))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await denied.PostAsync($"/approvals/{overlongApprovalId}/reject", JsonContent.Create(new { note = "no" }))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        (await approver.PostAsync($"/approvals/{Guid.NewGuid()}/approve", JsonContent.Create(new { }))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await approver.PostAsync($"/approvals/{Guid.NewGuid()}/reject", JsonContent.Create(new { note = "missing" }))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var overlong = await approver.PostAsync($"/approvals/{overlongApprovalId}/approve", JsonContent.Create(new { note = new string('x', 2001) }));
        overlong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await host.AssertAsync(TenantId, async db =>
            (await db.Approvals.SingleAsync(row => row.Id == overlongApprovalId)).Status.ShouldBe("Pending"));
        host.Jobs.Enqueued.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Reject_requires_note_records_reason_and_enqueues_resume_without_executed_writes()
    {
        await using var host = await ApprovalApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tenants.Add(Tenant(TenantId, "{}"));
            db.Tickets.Add(Ticket(ticketId, TenantId, "AwaitingApproval", "Refund request"));
            db.Executions.Add(Execution(executionId, TenantId, ticketId, "AwaitingApproval", "None", OperatorId, "corr-reject"));
            db.Approvals.Add(Approval(approvalId, TenantId, executionId, null, "Pending", BaseTime, BaseTime.AddHours(24)));
        });

        using var approver = host.Client("Approver", TenantId, ApproverId);
        foreach (var payload in new object?[] { new { }, new { note = "" }, new { note = "   " }, new { note = new string('x', 2001) } })
        {
            var invalid = await approver.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(payload));
            invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"Payload {JsonSerializer.Serialize(payload)} should be rejected.");
        }
        await host.AssertAsync(TenantId, async db =>
        {
            (await db.Approvals.SingleAsync(row => row.Id == approvalId)).Status.ShouldBe("Pending");
            (await db.AuditEvents.CountAsync(row => row.EntityType == "approval")).ShouldBe(0);
        });
        host.Jobs.Enqueued.ShouldBeEmpty();

        var reject = await approver.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = "  Refund exceeds policy  " }));
        reject.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await reject.Content.ReadFromJsonAsync<ApprovalResponse>(WebJson);
        body!.Status.ShouldBe("Rejected");
        body.DecisionNote.ShouldBe("Refund exceeds policy");
        body.DecidedByUserId.ShouldBe(ApproverId);
        body.DecidedAt.ShouldBe(host.Time.GetUtcNow());

        await host.AssertAsync(TenantId, async db =>
        {
            var stored = await db.Approvals.SingleAsync(row => row.Id == approvalId);
            stored.Status.ShouldBe("Rejected");
            stored.DecisionNote.ShouldBe("Refund exceeds policy");
            stored.DecidedByUserId.ShouldBe(ApproverId);
            var audits = await db.AuditEvents.Where(row => row.EntityId == approvalId.ToString()).ToListAsync();
            var audit = audits.ShouldHaveSingleItem();
            audit.Action.ShouldBe("approval.rejected");
            audit.ActorId.ShouldBe(ApproverId.ToString("D"));
            audit.ExecutionId.ShouldBe(executionId);
            audit.Summary.RootElement.GetProperty("decision").GetString().ShouldBe("Rejected");
            (await db.AuditEvents.CountAsync(row => row.Action == "tool.executed")).ShouldBe(0);
        });

        var job = host.Jobs.Enqueued.ShouldHaveSingleItem();
        job.Type.ShouldBe("ResumeExecution");
        JsonDocument.Parse(job.PayloadJson).RootElement.GetProperty("executionId").GetGuid().ShouldBe(executionId);
        (await approver.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = "again" }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await approver.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "flip" }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        host.Jobs.Enqueued.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Four_eyes_requires_a_different_approver_when_enabled_and_initiated_by_a_user()
    {
        await using var host = await ApprovalApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var webhookApprovalId = Guid.NewGuid();
        var disabledApprovalId = Guid.NewGuid();
        var disabledTenantId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tenants.Add(Tenant(TenantId, "{}"));
            db.Tickets.Add(Ticket(ticketId, TenantId, "AwaitingApproval", "User-initiated refund"));
            db.Executions.Add(Execution(executionId, TenantId, ticketId, "AwaitingApproval", "None", ApproverId, "corr-four-eyes"));
            db.Approvals.Add(Approval(approvalId, TenantId, executionId, null, "Pending", BaseTime, BaseTime.AddHours(24)));

            var webhookTicketId = Guid.NewGuid();
            var webhookExecutionId = Guid.NewGuid();
            db.Tickets.Add(Ticket(webhookTicketId, TenantId, "AwaitingApproval", "Webhook-initiated refund"));
            db.Executions.Add(Execution(webhookExecutionId, TenantId, webhookTicketId, "AwaitingApproval", "None", null, "corr-webhook"));
            db.Approvals.Add(Approval(webhookApprovalId, TenantId, webhookExecutionId, null, "Pending", BaseTime, BaseTime.AddHours(24)));
        });
        await host.SeedAsync(disabledTenantId, db =>
        {
            db.Tenants.Add(Tenant(disabledTenantId, """{"four_eyes_required":false}"""));
            var disabledTicketId = Guid.NewGuid();
            var disabledExecutionId = Guid.NewGuid();
            db.Tickets.Add(Ticket(disabledTicketId, disabledTenantId, "AwaitingApproval", "Disabled four-eyes refund"));
            db.Executions.Add(Execution(disabledExecutionId, disabledTenantId, disabledTicketId, "AwaitingApproval", "None", ApproverId, "corr-disabled"));
            db.Approvals.Add(Approval(disabledApprovalId, disabledTenantId, disabledExecutionId, null, "Pending", BaseTime, BaseTime.AddHours(24)));
        });

        using var initiator = host.Client("Approver", TenantId, ApproverId);
        var blockedApprove = await initiator.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "self approve" }));
        blockedApprove.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var blockedProblem = await blockedApprove.Content.ReadFromJsonAsync<JsonElement>();
        blockedProblem.GetProperty("detail").GetString()!.ShouldContain("Four-eyes");
        var blockedReject = await initiator.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = "self reject" }));
        blockedReject.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await host.AssertAsync(TenantId, async db =>
        {
            var stored = await db.Approvals.SingleAsync(row => row.Id == approvalId);
            stored.Status.ShouldBe("Pending");
            stored.DecidedByUserId.ShouldBeNull();
            (await db.AuditEvents.CountAsync(row => row.EntityType == "approval")).ShouldBe(0);
        });
        host.Jobs.Enqueued.ShouldBeEmpty();

        using var secondApprover = host.Client("Approver", TenantId, Approver2Id);
        var allowed = await secondApprover.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "second pair of eyes" }));
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var allowedBody = await allowed.Content.ReadFromJsonAsync<ApprovalResponse>(WebJson);
        allowedBody!.DecidedByUserId.ShouldBe(Approver2Id);
        host.Jobs.Enqueued.Count.ShouldBe(1);

        var webhookDecision = await initiator.PostAsync($"/approvals/{webhookApprovalId}/approve", JsonContent.Create(new { }));
        webhookDecision.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var disabledInitiator = host.Client("Approver", disabledTenantId, ApproverId);
        var disabledDecision = await disabledInitiator.PostAsync($"/approvals/{disabledApprovalId}/reject", JsonContent.Create(new { note = "allowed when disabled" }));
        disabledDecision.StatusCode.ShouldBe(HttpStatusCode.OK);
        var disabledBody = await disabledDecision.Content.ReadFromJsonAsync<ApprovalResponse>(WebJson);
        disabledBody!.Status.ShouldBe("Rejected");
        host.Jobs.Enqueued.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Expired_pending_approval_is_refused_marked_expired_and_enqueues_resume()
    {
        await using var host = await ApprovalApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tenants.Add(Tenant(TenantId, "{}"));
            db.Tickets.Add(Ticket(ticketId, TenantId, "AwaitingApproval", "Expired refund request"));
            db.Executions.Add(Execution(executionId, TenantId, ticketId, "AwaitingApproval", "None", OperatorId, "corr-expired"));
            db.Approvals.Add(Approval(approvalId, TenantId, executionId, null, "Pending", BaseTime, BaseTime.AddMinutes(30)));
        });

        using var approver = host.Client("Approver", TenantId, ApproverId);
        var listResponse = await approver.GetAsync("/approvals?status=Pending");
        var page = await listResponse.Content.ReadFromJsonAsync<PageResult<ApprovalResponse>>(WebJson);
        var listed = page!.Items.ShouldHaveSingleItem();
        listed.Status.ShouldBe("Pending");
        listed.Expired.ShouldBeTrue();

        var approve = await approver.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = "late" }));
        approve.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await approve.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("detail").GetString()!.ShouldContain("expired");

        await host.AssertAsync(TenantId, async db =>
        {
            var stored = await db.Approvals.SingleAsync(row => row.Id == approvalId);
            stored.Status.ShouldBe("Expired");
            stored.DecidedAt.ShouldBe(host.Time.GetUtcNow());
            stored.DecidedByUserId.ShouldBeNull();
            stored.DecisionNote.ShouldBeNull();
            var audit = (await db.AuditEvents.Where(row => row.EntityId == approvalId.ToString()).ToListAsync()).ShouldHaveSingleItem();
            audit.Action.ShouldBe("approval.expired");
            audit.ActorId.ShouldBe(ApproverId.ToString("D"));
            audit.CorrelationId.ShouldBe("corr-expired");
            audit.Summary.RootElement.GetProperty("trigger").GetString().ShouldBe("decision_attempt");
            audit.Summary.RootElement.GetProperty("requestedAction").GetString().ShouldBe("approved");
            (await db.AuditEvents.CountAsync(row => row.Action == "tool.executed")).ShouldBe(0);
        });
        var job = host.Jobs.Enqueued.ShouldHaveSingleItem();
        job.Type.ShouldBe("ResumeExecution");
        JsonDocument.Parse(job.PayloadJson).RootElement.GetProperty("executionId").GetGuid().ShouldBe(executionId);

        var rejectAfterExpiry = await approver.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = "late reject" }));
        rejectAfterExpiry.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        host.Jobs.Enqueued.Count.ShouldBe(1);
        await host.AssertAsync(TenantId, async db =>
            (await db.AuditEvents.CountAsync(row => row.EntityId == approvalId.ToString())).ShouldBe(1));
    }

    [Fact]
    public async Task Decisions_conflict_when_execution_is_already_terminal()
    {
        await using var host = await ApprovalApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tenants.Add(Tenant(TenantId, "{}"));
            db.Tickets.Add(Ticket(ticketId, TenantId, "Resolved", "Completed ticket"));
            db.Executions.Add(Execution(executionId, TenantId, ticketId, "Succeeded", "Resolved", OperatorId, "corr-terminal"));
            db.Approvals.Add(Approval(approvalId, TenantId, executionId, null, "Pending", BaseTime, BaseTime.AddHours(24)));
        });

        using var approver = host.Client("Approver", TenantId, ApproverId);
        (await approver.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await approver.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = "too late" }))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await host.AssertAsync(TenantId, async db =>
        {
            (await db.Approvals.SingleAsync(row => row.Id == approvalId)).Status.ShouldBe("Pending");
            (await db.AuditEvents.CountAsync(row => row.EntityType == "approval")).ShouldBe(0);
        });
        host.Jobs.Enqueued.ShouldBeEmpty();
    }

    [Fact]
    public void Approval_request_validators_enforce_note_rules()
    {
        var approve = new ApproveApprovalRequestValidator();
        approve.Validate(new ApproveApprovalRequest(null)).IsValid.ShouldBeTrue();
        approve.Validate(new ApproveApprovalRequest(new string('x', 2000))).IsValid.ShouldBeTrue();
        approve.Validate(new ApproveApprovalRequest(new string('x', 2001))).IsValid.ShouldBeFalse();

        var reject = new RejectApprovalRequestValidator();
        reject.Validate(new RejectApprovalRequest(null)).IsValid.ShouldBeFalse();
        reject.Validate(new RejectApprovalRequest("")).IsValid.ShouldBeFalse();
        reject.Validate(new RejectApprovalRequest("   ")).IsValid.ShouldBeFalse();
        reject.Validate(new RejectApprovalRequest(new string('x', 2001))).IsValid.ShouldBeFalse();
        reject.Validate(new RejectApprovalRequest(new string('x', 2000))).IsValid.ShouldBeTrue();
        reject.Validate(new RejectApprovalRequest("Rejected with a synthetic reason.")).IsValid.ShouldBeTrue();
    }

    private static Tenant Tenant(Guid id, string settingsJson) => new()
    {
        Id = id, Name = "Synthetic Tenant", Slug = "tenant-" + id.ToString("N")[..8], Settings = JsonDocument.Parse(settingsJson), CreatedAt = BaseTime
    };

    private static Ticket Ticket(Guid id, Guid tenantId, string status, string subject) => new()
    {
        Id = id, TenantId = tenantId, Source = "manual", Subject = subject, Body = "Synthetic body.",
        CustomerEmail = "ana@example.test", Status = status, Category = "billing_refund", Priority = "Normal", CreatedAt = BaseTime, UpdatedAt = BaseTime
    };

    private static Execution Execution(Guid id, Guid tenantId, Guid ticketId, string status, string outcome, Guid? initiatedByUserId, string correlationId) => new()
    {
        Id = id, TenantId = tenantId, TicketId = ticketId, Status = status, Outcome = outcome, CorrelationId = correlationId,
        InitiatedByUserId = initiatedByUserId, AgentConfigSnapshot = JsonDocument.Parse("{}"), CreatedAt = BaseTime,
        CompletedAt = status is "Succeeded" or "Failed" or "Abstained" or "Cancelled" ? BaseTime.AddMinutes(1) : null
    };

    private static ExecutionStep Step(Guid id, Guid tenantId, Guid executionId, int seq, string kind, string status, string outputJson) => new()
    {
        Id = id, TenantId = tenantId, ExecutionId = executionId, Seq = seq, Kind = kind, Name = kind, Status = status,
        Input = JsonDocument.Parse("{}"), Output = JsonDocument.Parse(outputJson)
    };

    private static Approval Approval(Guid id, Guid tenantId, Guid executionId, Guid? stepId, string status, DateTimeOffset requestedAt, DateTimeOffset expiresAt) => new()
    {
        Id = id, TenantId = tenantId, ExecutionId = executionId, StepId = stepId, ToolName = "billing.issue_refund",
        ProposedArgs = JsonDocument.Parse("""{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}"""),
        ArgsHash = "hash-" + id.ToString("N")[..8], RiskLevel = "WriteHigh", Reason = "WriteHigh tools always require approval.",
        PolicyRuleIds = ["POL-050"], Status = status, RequestedAt = requestedAt, ExpiresAt = expiresAt
    };

    private sealed class ApprovalApiHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private ApprovalApiHost(WebApplication app, FrozenClock time, RecordingJobQueue jobs)
        {
            _app = app;
            Time = time;
            Jobs = jobs;
        }

        public FrozenClock Time { get; }
        public RecordingJobQueue Jobs { get; }

        public static async Task<ApprovalApiHost> StartAsync()
        {
            var time = new FrozenClock(BaseTime.AddHours(1));
            var jobs = new RecordingJobQueue();
            var databaseName = Guid.NewGuid().ToString("N");
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ApprovalTestAuthenticationHandler>("test", _ => { });
            builder.Services.AddTriagentAuthorization();
            builder.Services.AddValidatorsFromAssemblyContaining<CreateTicketRequestValidator>();
            builder.Services.AddScoped(typeof(ValidationEndpointFilter<>));
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<IJobTenantScope, JobTenantScope>();
            builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
            builder.Services.AddScoped<TenantSaveChangesInterceptor>();
            builder.Services.AddDbContext<TriagentDbContext>((services, options) => options.UseInMemoryDatabase(databaseName)
                .AddInterceptors(services.GetRequiredService<TenantSaveChangesInterceptor>()));
            builder.Services.RemoveAll<TriagentDbContext>();
            builder.Services.AddScoped<TriagentDbContext>(services => new OrchestratorTestDbContext(
                services.GetRequiredService<DbContextOptions<TriagentDbContext>>(), services.GetRequiredService<ITenantContext>()));
            builder.Services.AddScoped<IAuditLog, AuditLogService>();
            builder.Services.AddSingleton<TimeProvider>(time);
            builder.Services.AddSingleton<IExecutionEventPublisher>(NoOpExecutionEventPublisher.Instance);
            builder.Services.AddSingleton<IJobQueue>(jobs);
            builder.Services.AddSingleton<Triagent.Application.Tools.IKnowledgeBaseSearch, NoOpKnowledgeBaseSearch>();

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapApprovalEndpoints();
            await app.StartAsync();
            return new ApprovalApiHost(app, time, jobs);
        }

        public HttpClient Client(string role, Guid tenantId, Guid? userId = null)
        {
            var client = _app.GetTestClient();
            client.DefaultRequestHeaders.Add("X-Test-Role", role);
            client.DefaultRequestHeaders.Add("X-Test-Tenant", tenantId.ToString("D"));
            client.DefaultRequestHeaders.Add("X-Test-Sub", (userId ?? OperatorId).ToString("D"));
            return client;
        }

        public async Task SeedAsync(Guid tenantId, Action<TriagentDbContext> seed)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            var tenantScope = scope.ServiceProvider.GetRequiredService<IJobTenantScope>();
            using (tenantScope.Begin(tenantId))
            {
                var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
                seed(db);
                await db.SaveChangesAsync();
            }
        }

        public async Task SeedAsync(Guid tenantId, Func<TriagentDbContext, Task> seed)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            var tenantScope = scope.ServiceProvider.GetRequiredService<IJobTenantScope>();
            using (tenantScope.Begin(tenantId))
            {
                var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
                await seed(db);
                await db.SaveChangesAsync();
            }
        }

        public async Task AssertAsync(Guid tenantId, Func<TriagentDbContext, Task> assert)
        {
            await using var scope = _app.Services.CreateAsyncScope();
            var tenantScope = scope.ServiceProvider.GetRequiredService<IJobTenantScope>();
            using (tenantScope.Begin(tenantId))
            {
                var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
                await assert(db);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class FrozenClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ApprovalTestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].FirstOrDefault() ?? "Operator";
            var tenant = Request.Headers["X-Test-Tenant"].FirstOrDefault() ?? TenantId.ToString("D");
            var sub = Request.Headers["X-Test-Sub"].FirstOrDefault() ?? OperatorId.ToString("D");
            var claims = new[] { new Claim("sub", sub), new Claim("tid", tenant), new Claim(ClaimTypes.Role, role) };
            var identity = new ClaimsIdentity(claims, "test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
