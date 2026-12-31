using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Triagent.Application.Orchestration;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Tools;
using Triagent.MockSystems;
using Xunit;

namespace Triagent.IntegrationTests.Reliability;

/// <summary>
/// REL-001..REL-010 reliability suite (docs/13 M5-S01, docs/09 G8). Each scenario drives duplicate approvals,
/// racing decisions, double-clicked UI actions, replayed webhooks, retries, and crash-gap recovery through the real
/// PostgreSQL API host or the real ToolGateway/connector HTTP stack against loopback MockSystems, then proves exactly
/// one business effect via MockSystems effect counts and duplicateSuppressed.
/// </summary>
public sealed class ReliabilityIdempotencyTests(ReliabilityFixture fixture) : IClassFixture<ReliabilityFixture>
{
    private static readonly string[] AllToolNames = ToolRegistry.All.Select(tool => tool.Name).ToArray();
    private static readonly DateTimeOffset BaseTime = ReliabilityFixture.BaseTime;

    [Fact]
    public async Task Rel001_Duplicate_approval_submit_produces_one_decision_audit_and_one_resume_job()
    {
        await using var host = await ReliabilityApiHost.StartAsync(fixture.ConnectionString, new ReliabilityTimeProvider(BaseTime));
        var tenantId = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var initiatorId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        await host.SeedAsync(tenantId, db =>
        {
            db.Tenants.Add(TenantRow(tenantId));
            db.Users.Add(UserRow(initiatorId, tenantId, "Operator", "initiator@rel.test"));
            db.Users.Add(UserRow(approverId, tenantId, "Approver", "approver@rel.test"));
            db.Tickets.Add(TicketRow(ticketId, tenantId, "AwaitingApproval"));
            db.Executions.Add(ExecutionRow(executionId, tenantId, ticketId, "AwaitingApproval", initiatorId, "corr-rel001"));
            db.Approvals.Add(ApprovalRow(approvalId, tenantId, executionId));
        });

        using var approver = host.Client("Approver", tenantId, approverId);
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            approver.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = $"duplicate click {index}" }))));
        try
        {
            responses.Count(response => response.StatusCode == HttpStatusCode.OK).ShouldBe(1);
            responses.Count(response => response.StatusCode == HttpStatusCode.Conflict).ShouldBe(7);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await host.AssertAsync(tenantId, async db =>
        {
            (await db.Approvals.SingleAsync(row => row.Id == approvalId)).Status.ShouldBe("Approved");
            (await db.AuditEvents.CountAsync(row => row.Action == "approval.approved")).ShouldBe(1);
            var job = await db.JobQueue.SingleAsync();
            job.Type.ShouldBe("ResumeExecution");
            JsonDocument.Parse(job.Payload.RootElement.GetRawText()).RootElement.GetProperty("executionId").GetGuid().ShouldBe(executionId);
        });
    }

    [Fact]
    public async Task Rel002_Racing_approve_and_reject_decisions_apply_once_with_one_resume_job()
    {
        await using var host = await ReliabilityApiHost.StartAsync(fixture.ConnectionString, new ReliabilityTimeProvider(BaseTime));
        var tenantId = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();
        var initiatorId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        await host.SeedAsync(tenantId, db =>
        {
            db.Tenants.Add(TenantRow(tenantId));
            db.Users.Add(UserRow(initiatorId, tenantId, "Operator", "initiator@rel.test"));
            db.Users.Add(UserRow(approverId, tenantId, "Approver", "approver@rel.test"));
            db.Tickets.Add(TicketRow(ticketId, tenantId, "AwaitingApproval"));
            db.Executions.Add(ExecutionRow(executionId, tenantId, ticketId, "AwaitingApproval", initiatorId, "corr-rel002"));
            db.Approvals.Add(ApprovalRow(approvalId, tenantId, executionId));
        });

        using var approver = host.Client("Approver", tenantId, approverId);
        var approveTasks = Enumerable.Range(0, 4).Select(index =>
            approver.PostAsync($"/approvals/{approvalId}/approve", JsonContent.Create(new { note = $"approve {index}" })));
        var rejectTasks = Enumerable.Range(0, 4).Select(index =>
            approver.PostAsync($"/approvals/{approvalId}/reject", JsonContent.Create(new { note = $"reject {index}" })));
        var responses = await Task.WhenAll(approveTasks.Concat(rejectTasks));
        try
        {
            responses.Count(response => response.StatusCode == HttpStatusCode.OK).ShouldBe(1);
            responses.Count(response => response.StatusCode == HttpStatusCode.Conflict).ShouldBe(7);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await host.AssertAsync(tenantId, async db =>
        {
            var approval = await db.Approvals.SingleAsync(row => row.Id == approvalId);
            approval.Status.ShouldBeOneOf("Approved", "Rejected");
            var decisionAudits = await db.AuditEvents
                .Where(row => row.Action == "approval.approved" || row.Action == "approval.rejected")
                .ToListAsync();
            decisionAudits.ShouldHaveSingleItem().Action.ShouldBe(approval.Status == "Approved" ? "approval.approved" : "approval.rejected");
            (await db.JobQueue.CountAsync()).ShouldBe(1);
            (await db.JobQueue.SingleAsync()).Type.ShouldBe("ResumeExecution");
        });
    }

    [Fact]
    public async Task Rel003_Double_clicked_ticket_run_creates_one_execution_and_one_job()
    {
        await using var host = await ReliabilityApiHost.StartAsync(fixture.ConnectionString, new ReliabilityTimeProvider(BaseTime));
        var tenantId = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var operatorId = Guid.NewGuid();
        await host.SeedAsync(tenantId, db =>
        {
            db.Tenants.Add(TenantRow(tenantId));
            db.Users.Add(UserRow(operatorId, tenantId, "Operator", "operator@rel.test"));
            db.Tickets.Add(TicketRow(ticketId, tenantId, "New"));
        });

        using var @operator = host.Client("Operator", tenantId, operatorId);
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            @operator.PostAsync($"/tickets/{ticketId}/run", JsonContent.Create(new { }))));
        try
        {
            responses.Count(response => response.StatusCode == HttpStatusCode.Accepted).ShouldBe(1);
            responses.Count(response => response.StatusCode == HttpStatusCode.Conflict).ShouldBe(7);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await host.AssertAsync(tenantId, async db =>
        {
            var execution = await db.Executions.SingleAsync();
            execution.TicketId.ShouldBe(ticketId);
            execution.Status.ShouldBe(ExecutionStatuses.Queued);
            (await db.ExecutionSteps.CountAsync(step => step.ExecutionId == execution.Id)).ShouldBe(ExecutionStepKinds.All.Count);
            (await db.AuditEvents.CountAsync(row => row.Action == "execution.requested")).ShouldBe(1);
            (await db.AuditEvents.CountAsync(row => row.Action == "execution.created")).ShouldBe(1);
            var job = await db.JobQueue.SingleAsync();
            job.Type.ShouldBe("RunExecution");
            JsonDocument.Parse(job.Payload.RootElement.GetRawText()).RootElement.GetProperty("executionId").GetGuid().ShouldBe(execution.Id);
        });
    }

    [Fact]
    public async Task Rel004_Double_clicked_execution_retry_creates_one_replacement_execution_and_one_job()
    {
        await using var host = await ReliabilityApiHost.StartAsync(fixture.ConnectionString, new ReliabilityTimeProvider(BaseTime));
        var tenantId = Guid.NewGuid();
        var ticketId = Guid.NewGuid();
        var operatorId = Guid.NewGuid();
        var sourceExecutionId = Guid.NewGuid();
        await host.SeedAsync(tenantId, db =>
        {
            db.Tenants.Add(TenantRow(tenantId));
            db.Users.Add(UserRow(operatorId, tenantId, "Operator", "operator@rel.test"));
            db.Tickets.Add(TicketRow(ticketId, tenantId, "Escalated"));
            db.Executions.Add(ExecutionRow(sourceExecutionId, tenantId, ticketId, "Failed", operatorId, "corr-rel004-source"));
        });

        using var @operator = host.Client("Operator", tenantId, operatorId);
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            @operator.PostAsync($"/executions/{sourceExecutionId}/retry", JsonContent.Create(new { }))));
        try
        {
            responses.Count(response => response.StatusCode == HttpStatusCode.Accepted).ShouldBe(1);
            responses.Count(response => response.StatusCode == HttpStatusCode.Conflict).ShouldBe(7);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await host.AssertAsync(tenantId, async db =>
        {
            var executions = await db.Executions.OrderBy(row => row.CreatedAt).ThenBy(row => row.Id).ToListAsync();
            executions.Count.ShouldBe(2);
            var replacement = executions.Single(row => row.Id != sourceExecutionId);
            replacement.TicketId.ShouldBe(ticketId);
            replacement.Status.ShouldBe(ExecutionStatuses.Queued);
            (await db.ExecutionSteps.CountAsync(step => step.ExecutionId == replacement.Id)).ShouldBe(ExecutionStepKinds.All.Count);
            (await db.AuditEvents.CountAsync(row => row.Action == "execution.retried")).ShouldBe(1);
            var job = await db.JobQueue.SingleAsync();
            job.Type.ShouldBe("RunExecution");
            JsonDocument.Parse(job.Payload.RootElement.GetRawText()).RootElement.GetProperty("executionId").GetGuid().ShouldBe(replacement.Id);
        });
    }

    [Fact]
    public async Task Rel005_Concurrent_and_sequential_replayed_webhooks_create_one_ticket_and_one_job()
    {
        var tenantId = Guid.NewGuid();
        const string secret = "synthetic-reliability-webhook-secret-over-32-bytes";
        await using var host = await ReliabilityApiHost.StartAsync(fixture.ConnectionString,
            new ReliabilityTimeProvider(BaseTime), new Dictionary<Guid, string> { [tenantId] = secret });
        await host.SeedAsync(tenantId, db =>
        {
            db.Tenants.Add(TenantRow(tenantId, """{"auto_run_on_intake":true}"""));
        });

        const string externalId = "REL-005-EXT";
        var body = JsonSerializer.Serialize(new
        {
            externalId, subject = "Replayed webhook ticket", body = "Synthetic webhook body.", customerEmail = "customer@example.test"
        });
        var timestamp = BaseTime.ToUnixTimeSeconds();
        var signature = SignWebhook(secret, timestamp, body);
        using var anonymous = host.AnonymousClient();

        async Task<HttpResponseMessage> SendAsync()
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/tickets")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            request.Headers.Add("X-Tenant-Id", tenantId.ToString("D"));
            request.Headers.Add("X-Timestamp", timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture));
            request.Headers.Add("X-Signature", signature);
            return await anonymous.SendAsync(request);
        }

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => SendAsync()));
        try
        {
            responses.ShouldAllBe(response => response.StatusCode == HttpStatusCode.Accepted);
            var payloads = await Task.WhenAll(responses.Select(response =>
                response.Content.ReadFromJsonAsync<Triagent.Api.Resources.WebhookEndpoints.WebhookTicketResponse>()));
            payloads.Count(payload => payload!.Status == "created").ShouldBe(1);
            payloads.Count(payload => payload!.Status == "duplicate").ShouldBe(7);
            payloads.ShouldAllBe(payload => payload!.ExternalId == externalId);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        using (var sequential = await SendAsync())
        {
            sequential.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            (await sequential.Content.ReadFromJsonAsync<Triagent.Api.Resources.WebhookEndpoints.WebhookTicketResponse>())!.Status.ShouldBe("duplicate");
        }

        await host.AssertAsync(tenantId, async db =>
        {
            var ticket = await db.Tickets.SingleAsync();
            ticket.ExternalId.ShouldBe(externalId);
            ticket.Source.ShouldBe("webhook");
            var job = await db.JobQueue.SingleAsync();
            job.Type.ShouldBe("RunExecution");
            JsonDocument.Parse(job.Payload.RootElement.GetRawText()).RootElement.GetProperty("ticketId").GetGuid().ShouldBe(ticket.Id);
        });
    }

    [Fact]
    public async Task Rel006_Retry_after_connector_failure_reuses_the_key_and_yields_one_refund_effect()
    {
        fixture.Mock.State.Reset();
        await using var harness = new ReliabilityGatewayHarness(fixture);
        const string orderId = "acme-retail-ord-003";
        const string customerId = "acme-retail-cus-003";
        var args = Args("""{"order_id":"acme-retail-ord-003","amount":10,"currency":"USD","reason_code":"damaged"}""");
        var executionId = Guid.NewGuid();
        var policy = RefundPolicy(orderId, customerId);
        var context = GatewayContext(executionId, 4, policy, ProofFor("billing.issue_refund", args, executionId, harness.Time.GetUtcNow()));
        var key = ToolGateway.ComputeIdempotencyKey(ReliabilityFixture.MockTenantId, executionId, 4, "billing.issue_refund",
            ApprovalArgsHash.Compute("billing.issue_refund", args));
        await harness.ResetAsync();
        await harness.SeedExecutionAsync(executionId);

        fixture.Mock.State.SetFaults(new FaultSettings(Outage: true));
        var failed = await harness.Gateway.ExecuteAsync("billing.issue_refund", args, context);
        failed.Succeeded.ShouldBeFalse();
        failed.ErrorCode.ShouldBe(ToolErrorCodes.ConnectorError);
        fixture.Mock.State.Orders("acme-retail").Single(order => order.Id == orderId).Refunded.ShouldBe(0m);
        var failedRecord = (await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync()).ShouldHaveSingleItem();
        failedRecord.Key.ShouldBe(key);
        failedRecord.Status.ShouldBe(ToolIdempotencyStatuses.Failed);

        fixture.Mock.State.SetFaults(new FaultSettings());
        var retried = await harness.Gateway.ExecuteAsync("billing.issue_refund", args, context);
        await harness.Db.SaveChangesAsync();

        retried.Succeeded.ShouldBeTrue();
        retried.IdempotentReplay.ShouldBeFalse();
        fixture.Mock.State.Orders("acme-retail").Single(order => order.Id == orderId).Refunded.ShouldBe(10m);
        fixture.Mock.State.DuplicateSuppressed.ShouldBe(0L);
        var record = (await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync()).ShouldHaveSingleItem();
        record.Id.ShouldBe(failedRecord.Id);
        record.Key.ShouldBe(key);
        record.Status.ShouldBe(ToolIdempotencyStatuses.Succeeded);
        record.Response.ShouldNotBeNull();
    }

    [Fact]
    public async Task Rel007_Worker_crash_after_connector_success_recovers_stale_in_progress_and_suppresses_duplicate_effect()
    {
        fixture.Mock.State.Reset();
        await using var harness = new ReliabilityGatewayHarness(fixture);
        const string orderId = "acme-retail-ord-003";
        const string customerId = "acme-retail-cus-003";
        var args = Args("""{"order_id":"acme-retail-ord-003","amount":10,"currency":"USD","reason_code":"damaged"}""");
        var executionId = Guid.NewGuid();
        var argsHash = ApprovalArgsHash.Compute("billing.issue_refund", args);
        var key = ToolGateway.ComputeIdempotencyKey(ReliabilityFixture.MockTenantId, executionId, 4, "billing.issue_refund", argsHash);
        var policy = RefundPolicy(orderId, customerId);
        var proof = ProofFor("billing.issue_refund", args, executionId, harness.Time.GetUtcNow(), expiresAt: harness.Time.GetUtcNow().AddHours(2));
        var context = GatewayContext(executionId, 4, policy, proof);
        await harness.ResetAsync();
        await harness.SeedExecutionAsync(executionId);

        // The connector succeeded at MockSystems (effect applied) and the worker crashed before recording Succeeded.
        using var http = new HttpClient { BaseAddress = fixture.Mock.BaseAddress };
        using (var request = new HttpRequestMessage(HttpMethod.Post, $"/api/acme-retail/billing/orders/{orderId}/refunds")
        {
            Content = JsonContent.Create(new { amount = 10m, currency = "USD", reasonCode = "damaged" })
        })
        {
            request.Headers.Add("Idempotency-Key", key);
            using var response = await http.SendAsync(request);
            response.StatusCode.ShouldBe(HttpStatusCode.Created);
        }
        fixture.Mock.State.Orders("acme-retail").Single(order => order.Id == orderId).Refunded.ShouldBe(10m);

        harness.Db.IdempotencyRecords.Add(new IdempotencyRecord
        {
            Id = Guid.CreateVersion7(), TenantId = ReliabilityFixture.MockTenantId, Key = key,
            ToolName = "billing.issue_refund", ArgsHash = argsHash, Status = ToolIdempotencyStatuses.InProgress,
            CreatedAt = harness.Time.GetUtcNow()
        });
        await harness.Db.SaveChangesAsync();

        var blocked = await harness.Gateway.ExecuteAsync("billing.issue_refund", args, context);
        blocked.Succeeded.ShouldBeFalse();
        blocked.ErrorCode.ShouldBe(ToolErrorCodes.IdempotencyInProgress);
        fixture.Mock.State.Orders("acme-retail").Single(order => order.Id == orderId).Refunded.ShouldBe(10m);
        fixture.Mock.State.DuplicateSuppressed.ShouldBe(0L);

        harness.Time.Advance(ToolGateway.InProgressLeaseDuration + TimeSpan.FromSeconds(1));
        var recovered = await harness.Gateway.ExecuteAsync("billing.issue_refund", args, context);
        await harness.Db.SaveChangesAsync();

        recovered.Succeeded.ShouldBeTrue();
        recovered.IdempotentReplay.ShouldBeFalse();
        recovered.Output!.Value.GetProperty("status").GetString().ShouldBe("accepted");
        fixture.Mock.State.Orders("acme-retail").Single(order => order.Id == orderId).Refunded.ShouldBe(10m);
        fixture.Mock.State.DuplicateSuppressed.ShouldBe(1L);
        var record = (await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync()).ShouldHaveSingleItem();
        record.Key.ShouldBe(key);
        record.Status.ShouldBe(ToolIdempotencyStatuses.Succeeded);
        record.Response.ShouldNotBeNull();
        record.CompletedAt.ShouldBe(harness.Time.GetUtcNow());
    }

    [Fact]
    public async Task Rel008_Gateway_replay_returns_stored_results_without_second_connector_effect_for_all_writes()
    {
        fixture.Mock.State.Reset();
        await using var harness = new ReliabilityGatewayHarness(fixture);
        var ticket = fixture.Mock.State.ImportTicket("acme-retail", "REL-008", "ana@example.test", "Reliability replay ticket")!;
        var executionId = Guid.NewGuid();
        var policy = GatewayPolicy("acme-retail-cus-001");
        await harness.ResetAsync();
        await harness.SeedExecutionAsync(executionId);

        var scenarios = new (string Tool, int StepSeq, JsonElement Args, bool RequiresProof)[]
        {
            ("helpdesk.add_internal_note", 4, Args($$"""{"ticket_id":"{{ticket.Id}}","note":"REL-008 note"}"""), false),
            ("helpdesk.update_ticket", 5, Args($$"""{"ticket_id":"{{ticket.Id}}","status":"pending","priority":"high","add_tags":["needs-human"]}"""), false),
            ("helpdesk.add_reply", 6, Args($$"""{"ticket_id":"{{ticket.Id}}","body":"REL-008 reply"}"""), true),
            ("email.send", 7, Args("""{"to":"ana@example.test","subject":"REL-008 subject","body":"REL-008 body"}"""), true),
        };
        foreach (var scenario in scenarios)
        {
            var proof = scenario.RequiresProof
                ? ProofFor(scenario.Tool, scenario.Args, executionId, harness.Time.GetUtcNow())
                : null;
            var context = GatewayContext(executionId, scenario.StepSeq, policy, proof, phase: scenario.Tool == "helpdesk.add_reply" ? "reply" : "tool_call");
            var first = await harness.Gateway.ExecuteAsync(scenario.Tool, scenario.Args, context);
            var replay = await harness.Gateway.ExecuteAsync(scenario.Tool, scenario.Args, context);

            first.Succeeded.ShouldBeTrue($"{scenario.Tool}: {first.ErrorCode} {first.Error}");
            first.IdempotentReplay.ShouldBeFalse();
            replay.Succeeded.ShouldBeTrue();
            replay.IdempotentReplay.ShouldBeTrue();
            JsonElement.DeepEquals(first.Output!.Value, replay.Output!.Value).ShouldBeTrue();
        }
        await harness.Db.SaveChangesAsync();

        var storedTicket = fixture.Mock.State.Tickets("acme-retail").Single(row => row.Id == ticket.Id);
        storedTicket.Notes.ShouldBe(["REL-008 note"]);
        storedTicket.Replies.ShouldBe(["REL-008 reply"]);
        storedTicket.Tags.Count(tag => tag == "needs-human").ShouldBe(1);
        storedTicket.Status.ShouldBe("pending");
        storedTicket.Priority.ShouldBe("high");
        fixture.Mock.State.Emails.Count.ShouldBe(1);
        fixture.Mock.State.Emails.Single().To.ShouldBe("ana@example.test");
        fixture.Mock.State.DuplicateSuppressed.ShouldBe(0L);
        var records = await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync();
        records.Count.ShouldBe(4);
        records.ShouldAllBe(row => row.Status == ToolIdempotencyStatuses.Succeeded && row.Response != null);
    }

    [Fact]
    public async Task Rel009_Provider_idempotency_suppresses_duplicate_helpdesk_and_email_writes_with_one_effect_each()
    {
        fixture.Mock.State.Reset();
        var ticket = fixture.Mock.State.ImportTicket("acme-retail", "REL-009", "ana@example.test", "Reliability provider ticket")!;
        using var http = new HttpClient { BaseAddress = fixture.Mock.BaseAddress };

        async Task<HttpResponseMessage[]> SendConcurrentAsync(HttpMethod method, string path, string key, object payload)
        {
            var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                SendWithKeyAsync(http, method, path, key, payload)));
            return responses;
        }

        var update = await SendConcurrentAsync(HttpMethod.Put, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}", "rel009-update",
            new { status = "pending", priority = "high", addTags = new[] { "vip" } });
        try
        {
            update.ShouldAllBe(response => response.StatusCode == HttpStatusCode.OK);
        }
        finally { foreach (var response in update) response.Dispose(); }

        var notes = await SendConcurrentAsync(HttpMethod.Post, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}/notes", "rel009-note",
            new { body = "REL-009 note" });
        try
        {
            notes.ShouldAllBe(response => response.StatusCode == HttpStatusCode.OK);
            var noteBodies = await Task.WhenAll(notes.Select(response => response.Content.ReadAsStringAsync()));
            noteBodies.Distinct(StringComparer.Ordinal).Count().ShouldBe(1);
        }
        finally { foreach (var response in notes) response.Dispose(); }

        var replies = await SendConcurrentAsync(HttpMethod.Post, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}/replies", "rel009-reply",
            new { body = "REL-009 reply" });
        try
        {
            replies.ShouldAllBe(response => response.StatusCode == HttpStatusCode.OK);
            var replyBodies = await Task.WhenAll(replies.Select(response => response.Content.ReadAsStringAsync()));
            replyBodies.Distinct(StringComparer.Ordinal).Count().ShouldBe(1);
        }
        finally { foreach (var response in replies) response.Dispose(); }

        var emails = await SendConcurrentAsync(HttpMethod.Post, "/api/acme-retail/email/send", "rel009-email",
            new { to = "ana@example.test", subject = "REL-009", body = "Synthetic reliability email." });
        try
        {
            emails.ShouldAllBe(response => response.StatusCode == HttpStatusCode.Accepted);
            var emailBodies = await Task.WhenAll(emails.Select(response => response.Content.ReadAsStringAsync()));
            emailBodies.Distinct(StringComparer.Ordinal).Count().ShouldBe(1);
        }
        finally { foreach (var response in emails) response.Dispose(); }

        var stored = fixture.Mock.State.Tickets("acme-retail").Single(row => row.Id == ticket.Id);
        stored.Notes.ShouldBe(["REL-009 note"]);
        stored.Replies.ShouldBe(["REL-009 reply"]);
        stored.Tags.Count(tag => tag == "vip").ShouldBe(1);
        stored.Status.ShouldBe("pending");
        stored.Priority.ShouldBe("high");
        fixture.Mock.State.Emails.Count.ShouldBe(1);
        fixture.Mock.State.DuplicateSuppressed.ShouldBe(12L);

        using (var mismatched = await SendWithKeyAsync(http, HttpMethod.Put, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}", "rel009-note",
            new { status = "open" }))
        {
            mismatched.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }
        using (var tooLong = await SendWithKeyAsync(http, HttpMethod.Post, $"/api/acme-retail/helpdesk/tickets/{ticket.Id}/notes",
            new string('k', 201), new { body = "should not apply" }))
        {
            tooLong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
        fixture.Mock.State.Tickets("acme-retail").Single(row => row.Id == ticket.Id).Notes.Length.ShouldBe(1);
    }

    [Fact]
    public async Task Rel010_Concurrent_billing_writes_yield_exactly_one_credit_cancellation_and_refund_effect()
    {
        fixture.Mock.State.Reset();
        const string orderId = "acme-retail-ord-003";
        const string creditCustomerId = "acme-retail-cus-001";
        const string subscriptionId = "acme-retail-sub-002";

        // Two independent gateway instances race on the same idempotency key; PostgreSQL unique constraint plus
        // the idempotency record guarantee only one dispatch reaches MockSystems.
        await using (var firstHarness = new ReliabilityGatewayHarness(fixture))
        await using (var secondHarness = new ReliabilityGatewayHarness(fixture))
        {
            var args = Args($$"""{"customer_id":"{{creditCustomerId}}","amount":12,"currency":"USD","reason_code":"goodwill"}""");
            var executionId = Guid.NewGuid();
            var policy = GatewayPolicy(creditCustomerId);
            var proof = ProofFor("billing.apply_credit", args, executionId, firstHarness.Time.GetUtcNow());
            var firstContext = GatewayContext(executionId, 4, policy, proof);
            var secondContext = GatewayContext(executionId, 4, policy, proof);
            await firstHarness.ResetAsync();
            await firstHarness.SeedExecutionAsync(executionId);

            var results = await Task.WhenAll(
                firstHarness.Gateway.ExecuteAsync("billing.apply_credit", args, firstContext),
                secondHarness.Gateway.ExecuteAsync("billing.apply_credit", args, secondContext));

            results.Count(result => result.Succeeded && !result.IdempotentReplay).ShouldBe(1);
            results.Count(result => result.Succeeded).ShouldBeGreaterThanOrEqualTo(1);
            results.ShouldAllBe(result => result.Succeeded || result.ErrorCode == ToolErrorCodes.IdempotencyInProgress);
            fixture.Mock.State.Customers("acme-retail").Single(customer => customer.Id == creditCustomerId).CreditBalance.ShouldBe(12m);
            var key = ToolGateway.ComputeIdempotencyKey(ReliabilityFixture.MockTenantId, executionId, 4, "billing.apply_credit",
                ApprovalArgsHash.Compute("billing.apply_credit", args));
            var record = await firstHarness.Db.IdempotencyRecords.AsNoTracking().SingleAsync(row => row.Key == key);
            record.Status.ShouldBe(ToolIdempotencyStatuses.Succeeded);
        }

        fixture.Mock.State.Reset();
        var http = new HttpClient { BaseAddress = fixture.Mock.BaseAddress };
        try
        {
            var creditResponses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                SendWithKeyAsync(http, HttpMethod.Post, $"/api/acme-retail/billing/customers/{creditCustomerId}/credits", "rel010-credit",
                    new { amount = 12m, currency = "USD", reasonCode = "goodwill" })));
            try
            {
                creditResponses.Count(response => response.StatusCode == HttpStatusCode.Created).ShouldBe(1);
                creditResponses.Count(response => response.StatusCode == HttpStatusCode.OK).ShouldBe(3);
            }
            finally { foreach (var response in creditResponses) response.Dispose(); }

            var cancelResponses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                SendWithKeyAsync(http, HttpMethod.Post, $"/api/acme-retail/billing/subscriptions/{subscriptionId}/cancellations", "rel010-cancel",
                    new { effective = "now", reasonCode = "customer_request" })));
            try
            {
                cancelResponses.Count(response => response.StatusCode == HttpStatusCode.Created).ShouldBe(1);
                cancelResponses.Count(response => response.StatusCode == HttpStatusCode.OK).ShouldBe(3);
            }
            finally { foreach (var response in cancelResponses) response.Dispose(); }

            var refundResponses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                SendWithKeyAsync(http, HttpMethod.Post, $"/api/acme-retail/billing/orders/{orderId}/refunds", "rel010-refund",
                    new { amount = 10m, currency = "USD", reasonCode = "damaged" })));
            try
            {
                refundResponses.Count(response => response.StatusCode == HttpStatusCode.Created).ShouldBe(1);
                refundResponses.Count(response => response.StatusCode == HttpStatusCode.OK).ShouldBe(3);
            }
            finally { foreach (var response in refundResponses) response.Dispose(); }
        }
        finally
        {
            http.Dispose();
        }

        fixture.Mock.State.Customers("acme-retail").Single(customer => customer.Id == creditCustomerId).CreditBalance.ShouldBe(12m);
        var cancelled = fixture.Mock.State.Subscriptions("acme-retail").Single(subscription => subscription.Id == subscriptionId);
        cancelled.Status.ShouldBe("cancelled");
        cancelled.CancellationEffective.ShouldBe("now");
        fixture.Mock.State.Orders("acme-retail").Single(order => order.Id == orderId).Refunded.ShouldBe(10m);
        fixture.Mock.State.DuplicateSuppressed.ShouldBe(9L);
    }

    private static async Task<HttpResponseMessage> SendWithKeyAsync(HttpClient client, HttpMethod method, string path, string key, object payload)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private static string SignWebhook(string secret, long timestamp, string body)
    {
        var signedContent = Encoding.UTF8.GetBytes(timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture) + "." + body);
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signedContent));
    }

    private static Tenant TenantRow(Guid id, string settingsJson = "{}") => new()
    {
        Id = id, Name = "Synthetic Reliability Tenant", Slug = "reliability-" + id.ToString("N")[..12],
        Settings = JsonDocument.Parse(settingsJson), CreatedAt = BaseTime
    };

    private static User UserRow(Guid id, Guid tenantId, string role, string email) => new()
    {
        Id = id, TenantId = tenantId, Email = email, DisplayName = "Synthetic " + role,
        PasswordHash = "synthetic-hash", Role = role, IsActive = true, CreatedAt = BaseTime
    };

    private static Triagent.Infrastructure.Persistence.Ticket TicketRow(Guid id, Guid tenantId, string status) => new()
    {
        Id = id, TenantId = tenantId, Source = "manual", Subject = "Synthetic reliability ticket",
        Body = "Synthetic ticket body.", CustomerEmail = "ana@example.test", Status = status,
        CreatedAt = BaseTime, UpdatedAt = BaseTime
    };

    private static Execution ExecutionRow(Guid id, Guid tenantId, Guid ticketId, string status, Guid? initiatedByUserId, string correlationId) => new()
    {
        Id = id, TenantId = tenantId, TicketId = ticketId, Status = status, Outcome = "None",
        CorrelationId = correlationId, InitiatedByUserId = initiatedByUserId,
        AgentConfigSnapshot = JsonDocument.Parse("{}"), CreatedAt = BaseTime,
        CompletedAt = status is "Succeeded" or "Failed" or "Abstained" or "Cancelled" ? BaseTime.AddMinutes(1) : null
    };

    private static Approval ApprovalRow(Guid id, Guid tenantId, Guid executionId) => new()
    {
        Id = id, TenantId = tenantId, ExecutionId = executionId, ToolName = "billing.issue_refund",
        ProposedArgs = JsonDocument.Parse("""{"order_id":"ord-1","amount":149.99,"currency":"USD","reason_code":"damaged"}"""),
        ArgsHash = "hash-" + id.ToString("N")[..8], RiskLevel = "WriteHigh",
        Reason = "WriteHigh tools always require approval.", PolicyRuleIds = ["POL-050"], Status = "Pending",
        RequestedAt = BaseTime, ExpiresAt = BaseTime.AddHours(24)
    };

    private static JsonElement Args(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static PolicyContext GatewayPolicy(string verifiedCustomerId, JsonElement? order = null, JsonElement? subscription = null) => new()
    {
        AllowedTools = AllToolNames,
        VerifiedCustomerId = verifiedCustomerId,
        Orders = order is { } orderElement ? [orderElement] : [],
        Subscription = subscription,
        ClassificationCategory = "order_status",
        ClassificationConfidence = 0.9
    };

    private static PolicyContext RefundPolicy(string orderId, string customerId) => GatewayPolicy(customerId,
        order: JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["id"] = orderId, ["customerId"] = customerId, ["status"] = "Delivered",
            ["delivered_at"] = "2026-12-09T00:00:00Z", ["total"] = 71m, ["refunded"] = 0m, ["currency"] = "USD"
        }));

    private static ToolInvocationContext GatewayContext(Guid executionId, int? stepSeq, PolicyContext policy,
        ToolApprovalProof? approval = null, string? idempotencyKey = null, string phase = "tool_call") => new()
    {
        ExecutionId = executionId,
        CorrelationId = "corr-reliability-gateway",
        StepSeq = stepSeq,
        Phase = phase,
        IdempotencyKey = idempotencyKey,
        Approval = approval,
        Policy = policy,
        CustomerId = policy.VerifiedCustomerId
    };

    private static ToolApprovalProof ProofFor(string tool, JsonElement args, Guid executionId, DateTimeOffset now,
        DateTimeOffset? expiresAt = null) => new(
        tool,
        ApprovalArgsHash.Compute(tool, args),
        expiresAt ?? now.AddHours(2),
        "Approved",
        Guid.NewGuid(),
        Guid.NewGuid(),
        now.AddMinutes(-5),
        executionId);
}
