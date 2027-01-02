using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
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
using Triagent.Api.Auditing;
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
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ExecutionEndpointTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid OtherTenantId = Guid.Parse("66666666-2222-4333-8444-555555555555");
    private static readonly Guid OperatorId = Guid.Parse("77777777-2222-4333-8444-555555555555");
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-12-23T10:00:00Z");

    [Fact]
    public async Task Execution_reads_are_viewer_scoped_and_tenant_isolated_with_detail_summaries()
    {
        await using var host = await ExecutionApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var foreignExecutionId = Guid.NewGuid();
        var stepIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var approvalId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tickets.Add(Ticket(ticketId, TenantId, "New"));
            db.Executions.Add(Execution(executionId, TenantId, ticketId, "Succeeded", "Resolved"));
            db.ExecutionSteps.Add(Step(stepIds[0], TenantId, executionId, 2, "Retrieve", "Succeeded"));
            db.ExecutionSteps.Add(Step(stepIds[1], TenantId, executionId, 1, "Classify", "Succeeded"));
            db.LlmCalls.Add(new LlmCall { Id = Guid.NewGuid(), TenantId = TenantId, ExecutionId = executionId, StepId = stepIds[1],
                Purpose = "classify", Provider = "mock", Model = "mock", PromptVersion = "classify-v1", PromptTokens = 40,
                CompletionTokens = 10, CostUsd = 0.001m, LatencyMs = 120, Status = "Ok", PromptText = "sensitive prompt", ResponseText = "sensitive response", CreatedAt = BaseTime });
            db.LlmCalls.Add(new LlmCall { Id = Guid.NewGuid(), TenantId = TenantId, ExecutionId = executionId, StepId = stepIds[0],
                Purpose = "plan", Provider = "mock", Model = "mock", PromptVersion = "plan-v1", PromptTokens = 60,
                CompletionTokens = 20, CostUsd = 0.002m, LatencyMs = 180, Status = "Ok", CreatedAt = BaseTime.AddSeconds(1) });
            db.Approvals.Add(new Approval { Id = approvalId, TenantId = TenantId, ExecutionId = executionId, StepId = stepIds[0],
                ToolName = "helpdesk.add_internal_note", ProposedArgs = JsonDocument.Parse("{}"), ArgsHash = "hash-a", RiskLevel = "WriteLow",
                Reason = "Synthetic reason", PolicyRuleIds = ["POL-050"], Status = "Approved", RequestedAt = BaseTime,
                ExpiresAt = BaseTime.AddHours(24), DecidedAt = BaseTime.AddMinutes(1) });
        });
        await host.SeedAsync(OtherTenantId, db =>
        {
            db.Tickets.Add(Ticket(Guid.NewGuid(), OtherTenantId, "New"));
            db.Executions.Add(Execution(foreignExecutionId, OtherTenantId, Guid.NewGuid(), "Failed", "Escalated"));
        });

        using var viewer = host.Client("Viewer", TenantId);
        var list = await viewer.GetAsync("/executions");
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        var page = await list.Content.ReadFromJsonAsync<PageResult<ExecutionResponse>>(WebJson);
        page!.Total.ShouldBe(1);
        page.Items.ShouldHaveSingleItem().Id.ShouldBe(executionId);

        var detailResponse = await viewer.GetAsync($"/executions/{executionId}");
        detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var rawDetail = await detailResponse.Content.ReadAsStringAsync();
        rawDetail.ShouldNotContain("sensitive prompt");
        rawDetail.ShouldNotContain("sensitive response");
        var detail = JsonSerializer.Deserialize<ExecutionDetailResponse>(rawDetail, WebJson)!;
        detail.Status.ShouldBe("Succeeded");
        detail.Outcome.ShouldBe("Resolved");
        detail.Steps.Select(step => step.Seq).ShouldBe([1, 2]);
        detail.Steps[0].Kind.ShouldBe("Classify");
        detail.LlmCalls.Count.ShouldBe(2);
        detail.LlmCalls.PromptTokens.ShouldBe(100);
        detail.LlmCalls.CompletionTokens.ShouldBe(30);
        detail.LlmCalls.CostUsd.ShouldBe(0.003m);
        detail.LlmCalls.LatencyMs.ShouldBe(300);
        detail.LlmCalls.Calls.Select(call => call.Purpose).ShouldBe(["classify", "plan"]);
        var approval = detail.Approvals.ShouldHaveSingleItem();
        approval.Id.ShouldBe(approvalId);
        approval.ToolName.ShouldBe("helpdesk.add_internal_note");
        approval.PolicyRuleIds.ShouldBe(["POL-050"]);

        // Missing and foreign executions return the same 404 detail.
        var foreign = await viewer.GetAsync($"/executions/{foreignExecutionId}");
        var missing = await viewer.GetAsync($"/executions/{Guid.NewGuid()}");
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var foreignProblem = await foreign.Content.ReadFromJsonAsync<JsonElement>();
        var missingProblem = await missing.Content.ReadFromJsonAsync<JsonElement>();
        foreignProblem.GetProperty("detail").GetString().ShouldBe(missingProblem.GetProperty("detail").GetString());

        // Viewer cannot run, cancel, or retry.
        (await viewer.PostAsync($"/executions/{executionId}/cancel", JsonContent.Create(new { }))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.PostAsync($"/executions/{executionId}/retry", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.PostAsync($"/tickets/{ticketId}/run", JsonContent.Create(new { }))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Ticket_detail_includes_the_latest_execution_and_execution_audit_events_are_readable()
    {
        await using var host = await ExecutionApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        var olderId = Guid.NewGuid();
        var latestId = Guid.NewGuid();
        var stepId = Guid.NewGuid();
        var foreignTicketId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tickets.Add(Ticket(ticketId, TenantId, "New"));
            var older = Execution(olderId, TenantId, ticketId, "Failed", "Escalated");
            older.CreatedAt = BaseTime.AddMinutes(-10);
            var latest = Execution(latestId, TenantId, ticketId, "Succeeded", "Resolved");
            latest.CreatedAt = BaseTime;
            db.Executions.AddRange(older, latest);
            db.ExecutionSteps.Add(Step(stepId, TenantId, latestId, 1, "Classify", "Succeeded"));
        });
        await host.SeedAsync(OtherTenantId, db => db.Tickets.Add(Ticket(foreignTicketId, OtherTenantId, "New")));
        using var viewer = host.Client("Viewer", TenantId);

        var detailResponse = await viewer.GetAsync($"/tickets/{ticketId}");
        detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var detail = await detailResponse.Content.ReadFromJsonAsync<TicketDetailResponse>(WebJson);
        detail!.Ticket.Id.ShouldBe(ticketId);
        detail.Ticket.Status.ShouldBe("New");
        detail.LatestExecution.ShouldNotBeNull();
        detail.LatestExecution.Id.ShouldBe(latestId);
        detail.LatestExecution.Status.ShouldBe("Succeeded");
        detail.LatestExecution.Outcome.ShouldBe("Resolved");
        detail.LatestExecution.CreatedAt.ShouldBe(BaseTime);

        (await viewer.GetAsync($"/tickets/{Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await viewer.GetAsync($"/tickets/{foreignTicketId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var operatorClient = host.Client("Operator", TenantId);
        var runResponse = await operatorClient.PostAsync($"/tickets/{ticketId}/run", JsonContent.Create(new { }));
        runResponse.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var run = await runResponse.Content.ReadFromJsonAsync<RunExecutionResponse>(WebJson);
        var auditResponse = await viewer.GetAsync($"/audit-events?ExecutionId={run!.ExecutionId}");
        auditResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var audit = await auditResponse.Content.ReadFromJsonAsync<AuditEventPage>(WebJson);
        audit!.Items.ShouldContain(entry => entry.Action == "execution.requested");
        audit.Items.ShouldAllBe(entry => entry.ExecutionId == run.ExecutionId);
    }

    [Fact]
    public async Task Execution_list_honours_filters_and_pagination()
    {
        await using var host = await ExecutionApiHost.StartAsync();
        var ticketA = Guid.NewGuid();
        var ticketB = Guid.NewGuid();
        var executions = new[]
        {
            (Id: Guid.NewGuid(), Ticket: ticketA, Status: "Failed", Outcome: "Escalated", Created: BaseTime.AddMinutes(-30)),
            (Id: Guid.NewGuid(), Ticket: ticketA, Status: "Succeeded", Outcome: "Resolved", Created: BaseTime.AddMinutes(-20)),
            (Id: Guid.NewGuid(), Ticket: ticketB, Status: "Failed", Outcome: "Escalated", Created: BaseTime.AddMinutes(-10))
        };
        await host.SeedAsync(TenantId, db =>
        {
            db.Tickets.Add(Ticket(ticketA, TenantId, "New"));
            db.Tickets.Add(Ticket(ticketB, TenantId, "New"));
            foreach (var item in executions)
            {
                var execution = Execution(item.Id, TenantId, item.Ticket, item.Status, item.Outcome);
                execution.CreatedAt = item.Created;
                db.Executions.Add(execution);
            }
        });
        using var viewer = host.Client("Viewer", TenantId);

        var failed = await viewer.GetFromJsonAsync<PageResult<ExecutionResponse>>("/executions?status=Failed", WebJson);
        failed!.Total.ShouldBe(2);
        failed.Items.Select(item => item.Id).ShouldBe([executions[2].Id, executions[0].Id]);

        var escalated = await viewer.GetFromJsonAsync<PageResult<ExecutionResponse>>("/executions?outcome=Escalated&ticketId=" + ticketA, WebJson);
        escalated!.Items.ShouldHaveSingleItem().Id.ShouldBe(executions[0].Id);

        var window = await viewer.GetFromJsonAsync<PageResult<ExecutionResponse>>(
            $"/executions?from={Uri.EscapeDataString(BaseTime.AddMinutes(-25).ToString("O"))}&to={Uri.EscapeDataString(BaseTime.AddMinutes(-5).ToString("O"))}", WebJson);
        window!.Items.Select(item => item.Id).ShouldBe([executions[2].Id, executions[1].Id]);

        var paged = await viewer.GetFromJsonAsync<PageResult<ExecutionResponse>>("/executions?page=2&pageSize=1", WebJson);
        paged!.Total.ShouldBe(3);
        paged.Page.ShouldBe(2);
        paged.PageSize.ShouldBe(1);
        paged.Items.ShouldHaveSingleItem().Id.ShouldBe(executions[1].Id);

        (await viewer.GetAsync("/executions?status=Bogus")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await viewer.GetAsync("/executions?outcome=Bogus")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await viewer.GetAsync($"/executions?from={Uri.EscapeDataString(BaseTime.ToString("O"))}&to={Uri.EscapeDataString(BaseTime.AddHours(-1).ToString("O"))}"))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await viewer.GetAsync("/executions?pageSize=101")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Manual_run_queues_an_execution_for_the_worker_and_honours_the_agent_selection()
    {
        await using var host = await ExecutionApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        var otherTicketId = Guid.NewGuid();
        var defaultAgentId = Guid.NewGuid();
        var secondaryAgentId = Guid.NewGuid();
        var disabledAgentId = Guid.NewGuid();
        var foreignAgentId = Guid.NewGuid();
        var foreignTicketId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tickets.Add(Ticket(ticketId, TenantId, "New"));
            db.Tickets.Add(Ticket(otherTicketId, TenantId, "New"));
            db.Agents.Add(Agent(defaultAgentId, TenantId, "Default Agent", isDefault: true, isEnabled: true, version: 4));
            db.Agents.Add(Agent(secondaryAgentId, TenantId, "Secondary Agent", isDefault: false, isEnabled: true, version: 2));
            db.Agents.Add(Agent(disabledAgentId, TenantId, "Disabled Agent", isDefault: false, isEnabled: false, version: 1));
        });
        await host.SeedAsync(OtherTenantId, db =>
        {
            db.Tickets.Add(Ticket(foreignTicketId, OtherTenantId, "New"));
            db.Agents.Add(Agent(foreignAgentId, OtherTenantId, "Foreign Agent", isDefault: true, isEnabled: true, version: 1));
        });
        using var client = host.Client("Operator", TenantId);

        var response = await client.PostAsync($"/tickets/{ticketId}/run", JsonContent.Create(new { }));
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var run = await response.Content.ReadFromJsonAsync<RunExecutionResponse>(WebJson);
        run!.ExecutionId.ShouldNotBe(Guid.Empty);
        response.Headers.Location!.ToString().ShouldBe($"/executions/{run.ExecutionId}");

        var job = host.Jobs.Enqueued.ShouldHaveSingleItem();
        job.TenantId.ShouldBe(TenantId);
        job.Type.ShouldBe("RunExecution");
        job.CorrelationId.ShouldNotBeNullOrWhiteSpace();
        using (var payload = JsonDocument.Parse(job.PayloadJson))
        {
            payload.RootElement.GetProperty("executionId").GetGuid().ShouldBe(run.ExecutionId);
            payload.RootElement.GetProperty("initiatedByUserId").GetGuid().ShouldBe(OperatorId);
        }

        await host.AssertAsync(TenantId, async db =>
        {
            var execution = await db.Executions.SingleAsync(row => row.Id == run.ExecutionId);
            execution.Status.ShouldBe("Queued");
            execution.Outcome.ShouldBe("None");
            execution.TicketId.ShouldBe(ticketId);
            execution.AgentId.ShouldBe(defaultAgentId);
            execution.AgentVersion.ShouldBe(4);
            execution.InitiatedByUserId.ShouldBe(OperatorId);
            execution.CreatedAt.ShouldBe(host.Time.GetUtcNow());
            using var snapshot = JsonDocument.Parse(execution.AgentConfigSnapshot.RootElement.GetRawText());
            snapshot.RootElement.GetProperty("agentId").GetGuid().ShouldBe(defaultAgentId);
            snapshot.RootElement.GetProperty("version").GetInt32().ShouldBe(4);
            var steps = await db.ExecutionSteps.Where(step => step.ExecutionId == run.ExecutionId).OrderBy(step => step.Seq).ToListAsync();
            steps.Select(step => step.Kind).ShouldBe(ExecutionStepKinds.All);
            steps.ShouldAllBe(step => step.Status == "Pending" && step.TenantId == TenantId);
            var actions = await db.AuditEvents.Where(entry => entry.ExecutionId == run.ExecutionId).Select(entry => entry.Action).ToListAsync();
            actions.ShouldContain("execution.created");
            actions.ShouldContain("execution.requested");
        });
        host.Events.Updated.ShouldContain(item => item.ExecutionId == run.ExecutionId && item.Status == "Queued" && item.Outcome == "None" && item.TenantId == TenantId);

        // A second run while the first is still active is a state conflict.
        (await client.PostAsync($"/tickets/{ticketId}/run", JsonContent.Create(new { agentId = secondaryAgentId })))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        host.Jobs.Enqueued.Count.ShouldBe(1);

        // Explicit agent selection snapshots that agent; no body behaves the same as an empty body.
        var secondaryResponse = await client.PostAsync($"/tickets/{otherTicketId}/run", JsonContent.Create(new { agentId = secondaryAgentId }));
        secondaryResponse.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var secondaryRun = await secondaryResponse.Content.ReadFromJsonAsync<RunExecutionResponse>(WebJson);
        await host.AssertAsync(TenantId, async db =>
        {
            var execution = await db.Executions.SingleAsync(row => row.Id == secondaryRun!.ExecutionId);
            execution.AgentId.ShouldBe(secondaryAgentId);
            execution.AgentVersion.ShouldBe(2);
        });

        var emptyBodyTicket = Guid.NewGuid();
        await host.SeedAsync(TenantId, db => db.Tickets.Add(Ticket(emptyBodyTicket, TenantId, "New")));
        var emptyBodyResponse = await client.PostAsync($"/tickets/{emptyBodyTicket}/run", content: null);
        emptyBodyResponse.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        var disabledTicket = Guid.NewGuid();
        await host.SeedAsync(TenantId, db => db.Tickets.Add(Ticket(disabledTicket, TenantId, "New")));
        var disabledResponse = await client.PostAsync($"/tickets/{disabledTicket}/run", JsonContent.Create(new { agentId = disabledAgentId }));
        disabledResponse.StatusCode.ShouldBe((HttpStatusCode)422);

        var missingAgentTicket = Guid.NewGuid();
        await host.SeedAsync(TenantId, db => db.Tickets.Add(Ticket(missingAgentTicket, TenantId, "New")));
        (await client.PostAsync($"/tickets/{missingAgentTicket}/run", JsonContent.Create(new { agentId = Guid.NewGuid() })))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var foreignAgentTicket = Guid.NewGuid();
        await host.SeedAsync(TenantId, db => db.Tickets.Add(Ticket(foreignAgentTicket, TenantId, "New")));
        (await client.PostAsync($"/tickets/{foreignAgentTicket}/run", JsonContent.Create(new { agentId = foreignAgentId })))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PostAsync($"/tickets/{foreignTicketId}/run", JsonContent.Create(new { })))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PostAsync($"/tickets/{Guid.NewGuid()}/run", JsonContent.Create(new { })))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Manual_ticket_creation_never_auto_runs()
    {
        await using var host = await ExecutionApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db => db.Agents.Add(Agent(Guid.NewGuid(), TenantId, "Default Agent", isDefault: true, isEnabled: true)));
        using var client = host.Client("Operator", TenantId);

        var created = await client.PostAsJsonAsync("/tickets", new CreateTicketRequest(
            "manual-1", "Manual ticket", "Synthetic body for the manual ticket.", "customer@example.test", null, null));
        created.StatusCode.ShouldBe(HttpStatusCode.Created);

        host.Jobs.Enqueued.ShouldBeEmpty();
        await host.AssertAsync(TenantId, async db =>
        {
            (await db.Tickets.CountAsync()).ShouldBe(1);
            (await db.Executions.CountAsync()).ShouldBe(0);
        });
    }

    [Fact]
    public async Task Cancel_marks_execution_cancelled_supersedes_approvals_skips_steps_and_publishes()
    {
        await using var host = await ExecutionApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var pendingApprovalId = Guid.NewGuid();
        var approvedApprovalId = Guid.NewGuid();
        var succeededStepId = Guid.NewGuid();
        var pendingStepId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tickets.Add(Ticket(ticketId, TenantId, "AwaitingApproval"));
            var execution = Execution(executionId, TenantId, ticketId, "AwaitingApproval", "None");
            execution.StartedAt = BaseTime;
            db.Executions.Add(execution);
            var succeeded = Step(succeededStepId, TenantId, executionId, 1, "Classify", "Succeeded");
            succeeded.StartedAt = BaseTime;
            succeeded.EndedAt = BaseTime.AddSeconds(1);
            succeeded.LatencyMs = 1000;
            db.ExecutionSteps.Add(succeeded);
            db.ExecutionSteps.Add(Step(pendingStepId, TenantId, executionId, 2, "ApprovalWait", "Pending"));
            db.Approvals.Add(Approval(pendingApprovalId, TenantId, executionId, "helpdesk.refund", "Pending"));
            db.Approvals.Add(Approval(approvedApprovalId, TenantId, executionId, "helpdesk.add_internal_note", "Approved"));
        });
        using var client = host.Client("Operator", TenantId);

        var response = await client.PostAsync($"/executions/{executionId}/cancel", null);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var cancelled = await response.Content.ReadFromJsonAsync<ExecutionResponse>(WebJson);
        cancelled!.Status.ShouldBe("Cancelled");
        cancelled.CompletedAt.ShouldBe(host.Time.GetUtcNow());

        await host.AssertAsync(TenantId, async db =>
        {
            var execution = await db.Executions.SingleAsync(row => row.Id == executionId);
            execution.Status.ShouldBe("Cancelled");
            execution.Outcome.ShouldBe("None");
            execution.CompletedAt.ShouldNotBeNull();
            var ticket = await db.Tickets.SingleAsync(row => row.Id == ticketId);
            ticket.Status.ShouldBe("Escalated");
            ticket.UpdatedAt.ShouldBe(host.Time.GetUtcNow());
            var steps = await db.ExecutionSteps.Where(step => step.ExecutionId == executionId).OrderBy(step => step.Seq).ToListAsync();
            steps[0].Status.ShouldBe("Succeeded");
            steps[0].LatencyMs.ShouldBe(1000);
            steps[1].Status.ShouldBe("Skipped");
            steps[1].LatencyMs.ShouldBe(0);
            steps[1].Output.RootElement.GetProperty("skippedReason").GetString().ShouldBe("cancelled");
            var pending = await db.Approvals.SingleAsync(row => row.Id == pendingApprovalId);
            pending.Status.ShouldBe("Superseded");
            pending.DecidedAt.ShouldBe(host.Time.GetUtcNow());
            pending.DecisionNote.ShouldBe("Execution cancelled.");
            var approved = await db.Approvals.SingleAsync(row => row.Id == approvedApprovalId);
            approved.Status.ShouldBe("Approved");
            var audits = await db.AuditEvents.Where(entry => entry.ExecutionId == executionId).ToListAsync();
            audits.ShouldContain(entry => entry.Action == "execution.cancelled" && entry.ActorId == OperatorId.ToString() && entry.EntityType == "execution");
            audits.ShouldContain(entry => entry.Action == "step.skipped" && entry.EntityId == pendingStepId.ToString());
            audits.ShouldContain(entry => entry.Action == "approval.superseded" && entry.EntityId == pendingApprovalId.ToString());
            audits.ShouldNotContain(entry => entry.Action == "approval.superseded" && entry.EntityId == approvedApprovalId.ToString());
            (await ExecutionAuditInvariant.FindViolationsAsync(db)).ShouldBeEmpty();
        });
        host.Events.Updated.ShouldContain(item => item.ExecutionId == executionId && item.Status == "Cancelled" && item.TenantId == TenantId);

        // Cancelling again or cancelling a terminal execution is a conflict.
        (await client.PostAsync($"/executions/{executionId}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var succeededId = Guid.NewGuid();
        var secondTicket = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tickets.Add(Ticket(secondTicket, TenantId, "Resolved"));
            db.Executions.Add(Execution(succeededId, TenantId, secondTicket, "Succeeded", "Resolved"));
        });
        (await client.PostAsync($"/executions/{succeededId}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.PostAsync($"/executions/{Guid.NewGuid()}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var foreignTicket = Guid.NewGuid();
        var foreignExecution = Guid.NewGuid();
        await host.SeedAsync(OtherTenantId, db =>
        {
            db.Tickets.Add(Ticket(foreignTicket, OtherTenantId, "New"));
            db.Executions.Add(Execution(foreignExecution, OtherTenantId, foreignTicket, "Queued", "None"));
        });
        (await client.PostAsync($"/executions/{foreignExecution}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Retry_creates_a_new_queued_execution_for_the_same_ticket_and_enqueues_a_job()
    {
        await using var host = await ExecutionApiHost.StartAsync();
        var ticketId = Guid.NewGuid();
        var sourceExecutionId = Guid.NewGuid();
        var defaultAgentId = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tickets.Add(Ticket(ticketId, TenantId, "Escalated"));
            db.Agents.Add(Agent(defaultAgentId, TenantId, "Default Agent", isDefault: true, isEnabled: true, version: 5));
            db.Executions.Add(Execution(sourceExecutionId, TenantId, ticketId, "Failed", "Escalated"));
        });
        using var client = host.Client("Operator", TenantId);

        var response = await client.PostAsync($"/executions/{sourceExecutionId}/retry", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var retried = await response.Content.ReadFromJsonAsync<RunExecutionResponse>(WebJson);
        retried!.ExecutionId.ShouldNotBe(sourceExecutionId);
        response.Headers.Location!.ToString().ShouldBe($"/executions/{retried.ExecutionId}");

        await host.AssertAsync(TenantId, async db =>
        {
            var source = await db.Executions.SingleAsync(row => row.Id == sourceExecutionId);
            source.Status.ShouldBe("Failed");
            var created = await db.Executions.SingleAsync(row => row.Id == retried.ExecutionId);
            created.TicketId.ShouldBe(ticketId);
            created.Status.ShouldBe("Queued");
            created.Outcome.ShouldBe("None");
            created.AgentId.ShouldBe(defaultAgentId);
            created.AgentVersion.ShouldBe(5);
            created.InitiatedByUserId.ShouldBe(OperatorId);
            (await db.ExecutionSteps.CountAsync(step => step.ExecutionId == retried.ExecutionId)).ShouldBe(10);
            var audit = await db.AuditEvents.SingleAsync(entry => entry.Action == "execution.retried");
            audit.EntityId.ShouldBe(retried.ExecutionId.ToString());
            audit.ActorId.ShouldBe(OperatorId.ToString());
            audit.Summary.RootElement.GetProperty("sourceExecutionId").GetGuid().ShouldBe(sourceExecutionId);
        });

        var job = host.Jobs.Enqueued.ShouldHaveSingleItem();
        job.Type.ShouldBe("RunExecution");
        using (var payload = JsonDocument.Parse(job.PayloadJson))
            payload.RootElement.GetProperty("executionId").GetGuid().ShouldBe(retried.ExecutionId);
        host.Events.Updated.ShouldContain(item => item.ExecutionId == retried.ExecutionId && item.Status == "Queued");

        // Non-terminal executions cannot be retried; a retry is also rejected while another execution is active for the ticket.
        var runningTicket = Guid.NewGuid();
        var runningExecution = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tickets.Add(Ticket(runningTicket, TenantId, "Triaging"));
            db.Executions.Add(Execution(runningExecution, TenantId, runningTicket, "Running", "None"));
        });
        (await client.PostAsync($"/executions/{runningExecution}/retry", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var activeRetryTicket = Guid.NewGuid();
        var failedSource = Guid.NewGuid();
        await host.SeedAsync(TenantId, db =>
        {
            db.Tickets.Add(Ticket(activeRetryTicket, TenantId, "Escalated"));
            db.Executions.Add(Execution(failedSource, TenantId, activeRetryTicket, "Failed", "Escalated"));
            db.Executions.Add(Execution(Guid.NewGuid(), TenantId, activeRetryTicket, "AwaitingApproval", "None"));
        });
        (await client.PostAsync($"/executions/{failedSource}/retry", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.PostAsync($"/executions/{Guid.NewGuid()}/retry", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var foreignExecution = Guid.NewGuid();
        await host.SeedAsync(OtherTenantId, db =>
        {
            db.Tickets.Add(Ticket(Guid.NewGuid(), OtherTenantId, "Escalated"));
        });
        await host.SeedAsync(OtherTenantId, async db =>
        {
            var foreignTicketId = await db.Tickets.Select(ticket => ticket.Id).SingleAsync();
            db.Executions.Add(Execution(foreignExecution, OtherTenantId, foreignTicketId, "Failed", "Escalated"));
        });
        (await client.PostAsync($"/executions/{foreignExecution}/retry", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        host.Jobs.Enqueued.Count.ShouldBe(1);
    }

    private static Ticket Ticket(Guid id, Guid tenantId, string status) => new()
    {
        Id = id, TenantId = tenantId, Source = "manual", Subject = "Synthetic ticket", Body = "Synthetic body.",
        CustomerEmail = "customer@example.test", Status = status, CreatedAt = BaseTime, UpdatedAt = BaseTime
    };

    private static Agent Agent(Guid id, Guid tenantId, string name, bool isDefault, bool isEnabled, int version = 1) => new()
    {
        Id = id, TenantId = tenantId, Name = name, Description = "Synthetic agent", SystemPrompt = "You are a synthetic agent.",
        Model = "mock", Temperature = 0.2m, AllowedTools = ["helpdesk.add_internal_note"], IsDefault = isDefault, IsEnabled = isEnabled,
        Version = version, UpdatedAt = BaseTime
    };

    private static Execution Execution(Guid id, Guid tenantId, Guid ticketId, string status, string outcome) => new()
    {
        Id = id, TenantId = tenantId, TicketId = ticketId, Status = status, Outcome = outcome, CorrelationId = "corr-" + id.ToString("N")[..8],
        AgentConfigSnapshot = JsonDocument.Parse("{}"), CreatedAt = BaseTime, CompletedAt = status is "Succeeded" or "Failed" or "Abstained" or "Cancelled" ? BaseTime.AddMinutes(1) : null
    };

    private static ExecutionStep Step(Guid id, Guid tenantId, Guid executionId, int seq, string kind, string status) => new()
    {
        Id = id, TenantId = tenantId, ExecutionId = executionId, Seq = seq, Kind = kind, Name = kind, Status = status,
        Input = JsonDocument.Parse("{}"), Output = JsonDocument.Parse("{}")
    };

    private static Approval Approval(Guid id, Guid tenantId, Guid executionId, string toolName, string status) => new()
    {
        Id = id, TenantId = tenantId, ExecutionId = executionId, ToolName = toolName, ProposedArgs = JsonDocument.Parse("{}"),
        ArgsHash = "hash-" + id.ToString("N")[..8], RiskLevel = "WriteHigh", Reason = "Synthetic reason", PolicyRuleIds = ["POL-050"],
        Status = status, RequestedAt = BaseTime, ExpiresAt = BaseTime.AddHours(24)
    };

    private sealed class ExecutionApiHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private ExecutionApiHost(WebApplication app, FrozenClock time, RecordingJobQueue jobs, RecordingExecutionEventPublisher events)
        {
            _app = app;
            Time = time;
            Jobs = jobs;
            Events = events;
        }

        public FrozenClock Time { get; }
        public RecordingJobQueue Jobs { get; }
        public RecordingExecutionEventPublisher Events { get; }

        public static async Task<ExecutionApiHost> StartAsync()
        {
            var time = new FrozenClock(BaseTime.AddHours(1));
            var jobs = new RecordingJobQueue();
            var events = new RecordingExecutionEventPublisher();
            var databaseName = Guid.NewGuid().ToString("N");
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("test", _ => { });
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
            builder.Services.AddSingleton<IExecutionEventPublisher>(events);
            builder.Services.AddScoped<IExecutionPreparer, ExecutionPreparer>();
            builder.Services.AddSingleton<IJobQueue>(jobs);
            builder.Services.AddSingleton<Triagent.Application.Tools.IKnowledgeBaseSearch, NoOpKnowledgeBaseSearch>();

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapResourceEndpoints();
            app.MapExecutionEndpoints();
            app.MapAuditEndpoints();
            await app.StartAsync();
            return new ExecutionApiHost(app, time, jobs, events);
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

    private sealed class TestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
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

internal sealed record RecordingJob(Guid TenantId, string Type, string PayloadJson, string CorrelationId);

internal sealed class RecordingJobQueue : IJobQueue
{
    public List<RecordingJob> Enqueued { get; } = [];

    public Task<Guid> EnqueueAsync(Guid tenantId, string type, string payloadJson, string correlationId,
        int maxAttempts = 5, CancellationToken cancellationToken = default)
    {
        Enqueued.Add(new RecordingJob(tenantId, type, payloadJson, correlationId));
        return Task.FromResult(Guid.NewGuid());
    }

    public Task<JobLease?> ClaimNextAsync(string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<bool> HeartbeatAsync(Guid jobId, string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<bool> CompleteAsync(Guid jobId, string workerId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<JobFailureResult?> FailAsync(Guid jobId, string workerId, string safeErrorCode, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<JobPage> ListAsync(Guid tenantId, string? status, int page, int pageSize, CancellationToken cancellationToken = default) =>
        Task.FromResult(new JobPage([], 0, page, pageSize));

    public Task<JobReplayResult> ReplayAsync(Guid tenantId, Guid jobId, CancellationToken cancellationToken = default) =>
        Task.FromResult(JobReplayResult.NotFound());

    public Task<bool> AttachExecutionAsync(Guid jobId, Guid tenantId, Guid executionId, CancellationToken cancellationToken = default) =>
        Task.FromResult(true);
}

internal sealed record RecordedExecutionUpdated(Guid TenantId, Guid ExecutionId, string Status, string Outcome);
internal sealed record RecordedApprovalRequested(Guid TenantId, Guid ApprovalId, Guid ExecutionId, string ToolName);

internal sealed class RecordingExecutionEventPublisher : IExecutionEventPublisher
{
    public List<RecordedExecutionUpdated> Updated { get; } = [];
    public List<RecordedApprovalRequested> Approvals { get; } = [];

    public Task PublishExecutionUpdatedAsync(Guid tenantId, Guid executionId, string status, string outcome,
        CancellationToken cancellationToken = default)
    {
        Updated.Add(new RecordedExecutionUpdated(tenantId, executionId, status, outcome));
        return Task.CompletedTask;
    }

    public Task PublishApprovalRequestedAsync(Guid tenantId, Guid approvalId, Guid executionId, string toolName,
        CancellationToken cancellationToken = default)
    {
        Approvals.Add(new RecordedApprovalRequested(tenantId, approvalId, executionId, toolName));
        return Task.CompletedTask;
    }
}
