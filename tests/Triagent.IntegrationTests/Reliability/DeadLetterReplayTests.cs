using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Triagent.Api.Pagination;
using Triagent.Api.Resources;
using Triagent.Application.Jobs;
using Triagent.Application.Llm;
using Triagent.Application.Orchestration;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Jobs;
using Triagent.Infrastructure.Llm;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Tools;
using Triagent.MockSystems;
using Triagent.Worker;
using Xunit;
using PersistenceTicket = Triagent.Infrastructure.Persistence.Ticket;

namespace Triagent.IntegrationTests.Reliability;

/// <summary>
/// M5-S04 dead-letter and replay proof: admin listing/replay endpoints are admin-only, tenant-scoped, audited and
/// state/limit checked against PostgreSQL; replaying an execution that failed after a completed refund resumes from
/// the failed step and preserved idempotency keys, yielding exactly one refund and no duplicated LLM cost records.
/// </summary>
public sealed class DeadLetterReplayTests(ReliabilityFixture fixture) : IClassFixture<ReliabilityFixture>
{
    private static readonly Guid ApproverId = Guid.Parse("f0f0f0f0-1111-4111-8111-f0f0f0f0f0f0");
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private const string TenantSlug = "acme-retail";

    [Fact]
    public async Task Admin_jobs_endpoints_list_filter_and_replay_with_authorization_tenant_isolation_and_audit()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var adminAId = Guid.Parse("a1a1a1a1-1111-4111-8111-a1a1a1a1a1a1");
        var adminBId = Guid.Parse("b2b2b2b2-2222-4222-8222-b2b2b2b2b2b2");
        var operatorId = Guid.Parse("c3c3c3c3-3333-4333-8333-c3c3c3c3c3c3");
        var start = ReliabilityFixture.BaseTime;
        var deadJob = Guid.CreateVersion7();
        var queuedJob = Guid.CreateVersion7();
        var failedJob = Guid.CreateVersion7();
        var exhaustedJob = Guid.CreateVersion7();
        var foreignJob = Guid.CreateVersion7();
        var executionId = Guid.CreateVersion7();
        var ticketId = Guid.CreateVersion7();

        await using var host = await ReliabilityApiHost.StartAsync(fixture.ConnectionString, new ReliabilityTimeProvider(start));
        try
        {
            await host.SeedAsync(tenantA, db => db.Tenants.Add(new Tenant
            {
                Id = tenantA, Name = "Replay Tenant A", Slug = "replay-a-" + tenantA.ToString("N")[..8],
                Settings = JsonDocument.Parse("{}"), CreatedAt = start
            }));
            await host.SeedAsync(tenantA, db =>
            {
                db.Tickets.Add(new PersistenceTicket
                {
                    Id = ticketId, TenantId = tenantA, Source = "manual", Subject = "Synthetic failed ticket", Body = "Synthetic body.",
                    CustomerEmail = "replay-a@example.test", Status = "Failed", CreatedAt = start, UpdatedAt = start
                });
                db.Executions.Add(new Execution
                {
                    Id = executionId, TenantId = tenantA, TicketId = ticketId, Status = "Failed", Outcome = "Escalated",
                    CorrelationId = "corr-orig-a", AgentConfigSnapshot = JsonDocument.Parse("{}"), CreatedAt = start,
                    Error = "provider_unavailable"
                });
                db.JobQueue.Add(Job(deadJob, tenantA, "DeadLetter", "corr-orig-a", start.AddMinutes(1), attempts: 2,
                    lastError: "HandlerFailed", deadLetteredAt: start.AddMinutes(2), executionId: null));
                db.JobQueue.Add(Job(failedJob, tenantA, "Failed", "corr-failed-a", start.AddMinutes(2), attempts: 1,
                    lastError: "HandlerFailed", deadLetteredAt: null, executionId: executionId));
                db.JobQueue.Add(Job(exhaustedJob, tenantA, "DeadLetter", "corr-exhausted-a", start.AddMinutes(3), attempts: 5,
                    lastError: "LockExpired", deadLetteredAt: start.AddMinutes(4), replayCount: 3, maxReplays: 3));
                db.JobQueue.Add(Job(queuedJob, tenantA, "Queued", "corr-queued-a", start.AddMinutes(4), attempts: 0));
            });
            await host.SeedAsync(tenantB, db => db.Tenants.Add(new Tenant
            {
                Id = tenantB, Name = "Replay Tenant B", Slug = "replay-b-" + tenantB.ToString("N")[..8],
                Settings = JsonDocument.Parse("{}"), CreatedAt = start
            }));
            await host.SeedAsync(tenantB, db =>
            {
                db.JobQueue.Add(Job(foreignJob, tenantB, "DeadLetter", "corr-foreign-b", start.AddMinutes(1), attempts: 3,
                    lastError: "ForeignError", deadLetteredAt: start.AddMinutes(2)));
            });

            using var viewer = host.Client("Viewer", tenantA, operatorId);
            using var @operator = host.Client("Operator", tenantA, operatorId);
            using var approver = host.Client("Approver", tenantA, operatorId);
            using var adminA = host.Client("Admin", tenantA, adminAId);
            using var adminB = host.Client("Admin", tenantB, adminBId);

            using var anonymous = host.AnonymousClient();
            (await anonymous.GetAsync("/admin/jobs")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await anonymous.PostAsync($"/admin/jobs/{deadJob}/replay", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            foreach (var denied in new[] { viewer, @operator, approver })
            {
                (await denied.GetAsync("/admin/jobs")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
                (await denied.PostAsync($"/admin/jobs/{deadJob}/replay", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            }

            var allResponse = await adminA.GetAsync("/admin/jobs");
            allResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
            var all = await allResponse.Content.ReadFromJsonAsync<PageResult<AdminJobResponse>>(WebJson);
            all!.Total.ShouldBe(4);
            all.Items.Select(item => item.Id).ShouldBe(new[] { queuedJob, exhaustedJob, failedJob, deadJob });
            all.Items.ShouldNotContain(item => item.Id == foreignJob);
            all.Items[0].Status.ShouldBe("Queued");
            all.Items[0].Attempts.ShouldBe(0);

            var deadOnly = await (await adminA.GetAsync("/admin/jobs?status=DeadLetter")).Content
                .ReadFromJsonAsync<PageResult<AdminJobResponse>>(WebJson);
            deadOnly!.Total.ShouldBe(2);
            deadOnly.Items.Select(item => item.Id).ShouldBe(new[] { exhaustedJob, deadJob });
            var listedDead = deadOnly.Items[1];
            listedDead.Id.ShouldBe(deadJob);
            listedDead.Type.ShouldBe("RunExecution");
            listedDead.Status.ShouldBe("DeadLetter");
            listedDead.CorrelationId.ShouldBe("corr-orig-a");
            listedDead.Attempts.ShouldBe(2);
            listedDead.MaxAttempts.ShouldBe(5);
            listedDead.ReplayCount.ShouldBe(0);
            listedDead.MaxReplays.ShouldBe(3);
            listedDead.LastError.ShouldBe("HandlerFailed");
            listedDead.DeadLetteredAt.ShouldBe(start.AddMinutes(2));
            listedDead.ExecutionId.ShouldBeNull();

            var failedOnly = await (await adminA.GetAsync("/admin/jobs?status=Failed")).Content
                .ReadFromJsonAsync<PageResult<AdminJobResponse>>(WebJson);
            failedOnly!.Items.ShouldHaveSingleItem().Id.ShouldBe(failedJob);

            var paged = await (await adminA.GetAsync("/admin/jobs?page=1&pageSize=2")).Content
                .ReadFromJsonAsync<PageResult<AdminJobResponse>>(WebJson);
            paged!.Total.ShouldBe(4);
            paged.Page.ShouldBe(1);
            paged.PageSize.ShouldBe(2);
            paged.Items.Count.ShouldBe(2);

            var invalidStatus = await adminA.GetAsync("/admin/jobs?status=Bogus");
            invalidStatus.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            var invalidProblem = await invalidStatus.Content.ReadFromJsonAsync<JsonElement>();
            invalidProblem.GetProperty("errors").TryGetProperty("status", out _).ShouldBeTrue();
            (await adminA.GetAsync("/admin/jobs?page=0")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await adminA.GetAsync("/admin/jobs?pageSize=101")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

            var foreignList = await (await adminB.GetAsync("/admin/jobs")).Content
                .ReadFromJsonAsync<PageResult<AdminJobResponse>>(WebJson);
            foreignList!.Total.ShouldBe(1);
            foreignList.Items.ShouldHaveSingleItem().Id.ShouldBe(foreignJob);

            (await adminA.PostAsync($"/admin/jobs/{foreignJob}/replay", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await adminA.PostAsync($"/admin/jobs/{Guid.NewGuid()}/replay", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            var queuedConflict = await adminA.PostAsync($"/admin/jobs/{queuedJob}/replay", null);
            queuedConflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await queuedConflict.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!
                .ShouldContain("Only DeadLetter or Failed");
            var limitConflict = await adminA.PostAsync($"/admin/jobs/{exhaustedJob}/replay", null);
            limitConflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await limitConflict.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!
                .ShouldContain("maximum number of replays");

            var replayResponse = await adminA.PostAsync($"/admin/jobs/{deadJob}/replay", null);
            replayResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
            var replayed = await replayResponse.Content.ReadFromJsonAsync<AdminJobResponse>(WebJson);
            replayed!.Id.ShouldBe(deadJob);
            replayed.Status.ShouldBe("Queued");
            replayed.Attempts.ShouldBe(0);
            replayed.ReplayCount.ShouldBe(1);
            replayed.MaxReplays.ShouldBe(3);
            replayed.LastReplayAt.ShouldBe(start);
            replayed.RunAfter.ShouldBe(start);
            replayed.DeadLetteredAt.ShouldBeNull();
            replayed.CompletedAt.ShouldBeNull();
            replayed.LastError.ShouldBe("HandlerFailed");
            replayed.ExecutionId.ShouldBeNull();

            (await adminA.PostAsync($"/admin/jobs/{deadJob}/replay", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            var failedReplay = await adminA.PostAsync($"/admin/jobs/{failedJob}/replay", null);
            failedReplay.StatusCode.ShouldBe(HttpStatusCode.OK);
            var replayedFailed = await failedReplay.Content.ReadFromJsonAsync<AdminJobResponse>(WebJson);
            replayedFailed!.Status.ShouldBe("Queued");
            replayedFailed.ReplayCount.ShouldBe(1);
            replayedFailed.ExecutionId.ShouldBe(executionId);

            await host.AssertAsync(tenantA, async db =>
            {
                var storedDead = await db.JobQueue.SingleAsync(row => row.Id == deadJob);
                storedDead.Status.ShouldBe("Queued");
                storedDead.Attempts.ShouldBe(0);
                storedDead.ReplayCount.ShouldBe(1);
                storedDead.RunAfter.ShouldBe(start);
                storedDead.LastReplayAt.ShouldBe(start);
                storedDead.DeadLetteredAt.ShouldBeNull();
                storedDead.LockedBy.ShouldBeNull();
                storedDead.LockedUntil.ShouldBeNull();
                storedDead.LastError.ShouldBe("HandlerFailed");
                var storedExhausted = await db.JobQueue.SingleAsync(row => row.Id == exhaustedJob);
                storedExhausted.Status.ShouldBe("DeadLetter");
                storedExhausted.ReplayCount.ShouldBe(3);
                (await db.JobQueue.AnyAsync(row => row.Id == foreignJob)).ShouldBeFalse("tenant A must not see tenant B jobs");

                var audits = await db.AuditEvents.AsNoTracking().Where(row => row.Action == "job.replayed").OrderBy(row => row.OccurredAt).ToListAsync();
                audits.Count.ShouldBe(2);
                var deadAudit = audits.Single(row => row.EntityId == deadJob.ToString());
                deadAudit.ActorType.ShouldBe("User");
                deadAudit.ActorId.ShouldBe(adminAId.ToString());
                deadAudit.EntityType.ShouldBe("job");
                deadAudit.CorrelationId.ShouldBe("corr-orig-a");
                deadAudit.ExecutionId.ShouldBe(executionId, "replay audit links to the original execution even when the job row had no execution id");
                var deadSummary = deadAudit.Summary.RootElement;
                deadSummary.GetProperty("jobId").GetGuid().ShouldBe(deadJob);
                deadSummary.GetProperty("previousStatus").GetString().ShouldBe("DeadLetter");
                deadSummary.GetProperty("previousAttempts").GetInt32().ShouldBe(2);
                deadSummary.GetProperty("previousReplayCount").GetInt32().ShouldBe(0);
                deadSummary.GetProperty("replayCount").GetInt32().ShouldBe(1);
                deadSummary.GetProperty("maxReplays").GetInt32().ShouldBe(3);
                deadSummary.GetProperty("previousLastError").GetString().ShouldBe("HandlerFailed");
                deadSummary.GetProperty("previousDeadLetteredAt").GetDateTimeOffset().ShouldBe(start.AddMinutes(2));
                deadSummary.GetProperty("executionId").GetGuid().ShouldBe(executionId);
                deadSummary.GetProperty("originalCorrelationId").GetString().ShouldBe("corr-orig-a");
                deadSummary.GetProperty("previousExecutionId").ValueKind.ShouldBe(JsonValueKind.Null);

                var failedAudit = audits.Single(row => row.EntityId == failedJob.ToString());
                failedAudit.ExecutionId.ShouldBe(executionId);
                failedAudit.CorrelationId.ShouldBe("corr-failed-a");
                failedAudit.Summary.RootElement.GetProperty("previousStatus").GetString().ShouldBe("Failed");
                failedAudit.Summary.RootElement.GetProperty("previousExecutionId").GetGuid().ShouldBe(executionId);
            });
            await host.AssertAsync(tenantB, async db =>
            {
                (await db.AuditEvents.CountAsync(row => row.Action == "job.replayed")).ShouldBe(0);
                (await db.JobQueue.SingleAsync(row => row.Id == foreignJob)).Status.ShouldBe("DeadLetter");
            });
        }
        finally
        {
            // Keep the shared fixture queue clean so other tests in this class claim only the jobs they create.
            await DeleteTenantJobsAsync(tenantA);
            await DeleteTenantJobsAsync(tenantB);
        }
    }

    [Fact]
    public async Task Replay_after_partial_failure_resumes_from_failed_compose_without_duplicate_refund_or_llm_cost()
    {
        fixture.Mock.State.Reset();
        await using var harness = new ReliabilityGatewayHarness(fixture);
        await harness.ResetAsync();
        await SeedOrchestratorPrerequisitesAsync(harness.Db);
        var mockTicket = fixture.Mock.State.ImportTicket(TenantSlug, "replay-" + Guid.NewGuid().ToString("N")[..10],
            "cara.silva0@example.test", "Refund request for a damaged mug")!;
        var ticket = new PersistenceTicket
        {
            Id = Guid.CreateVersion7(), TenantId = ReliabilityFixture.MockTenantId, ExternalId = mockTicket.Id,
            Source = "manual", Subject = "Refund request for a damaged mug", Body = "The mug arrived damaged; please refund it.",
            CustomerEmail = "cara.silva0@example.test", Status = "New", CreatedAt = harness.Time.GetUtcNow(), UpdatedAt = harness.Time.GetUtcNow()
        };
        harness.Db.Tickets.Add(ticket);
        await harness.Db.SaveChangesAsync();

        const string orderId = "acme-retail-ord-003";
        var scripted = new ScriptedMockLlmClient();
        scripted.Enqueue(ClassificationJson(), 100, 40, "scripted-mock");
        scripted.Enqueue(PlanJson(orderId), 200, 60, "scripted-mock");
        scripted.EnqueueFailure(LlmFailureCodes.ProviderUnavailable, "Synthetic provider outage after the refund completed.");
        scripted.Enqueue(ComposeJson("Your refund has been processed."), 150, 50, "scripted-mock");
        var llmOptions = new LlmOptions { Provider = scripted.Provider };
        llmOptions.Pricing["scripted-mock"] = new LlmModelPrice { InputPerMillionUsd = 1_000_000m, OutputPerMillionUsd = 2_000_000m };
        var structured = new StructuredLlmService(scripted, new LlmCallRecorder(harness.Db), new LlmPriceTable(llmOptions),
            llmOptions, harness.Time, NullLogger<StructuredLlmService>.Instance);
        var orchestrator = new ExecutionOrchestrator(harness.Db, harness.TenantContext, structured, new EmptyKnowledgeBaseSearch(),
            harness.Gateway, harness.Audit, new OrchestrationOptions(), harness.Time, NullLogger<ExecutionOrchestrator>.Instance,
            NoOpExecutionEventPublisher.Instance);

        // First run: the refund needs approval, executes, and then Compose fails with provider_unavailable.
        var first = await orchestrator.StartAsync(ticket.Id, "corr-replay-partial");
        first.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        await ApprovePendingAsync(harness.Db);
        var failed = await orchestrator.ResumeAsync(first.ExecutionId);
        failed.Status.ShouldBe(ExecutionStatuses.Failed);
        failed.Error.ShouldBe(ExecutionErrorCodes.ProviderUnavailable);
        failed.Outcome.ShouldBe(ExecutionOutcomes.Escalated);
        fixture.Mock.State.Orders(TenantSlug).Single(order => order.Id == orderId).Refunded.ShouldBe(10m);
        var failedStep = await harness.Db.ExecutionSteps.SingleAsync(row => row.ExecutionId == first.ExecutionId && row.Kind == ExecutionStepKinds.ToolCall);
        failedStep.Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        var composeStep = await harness.Db.ExecutionSteps.SingleAsync(row => row.ExecutionId == first.ExecutionId && row.Kind == ExecutionStepKinds.Compose);
        composeStep.Status.ShouldBe(ExecutionStepStatuses.Failed);
        composeStep.Error.ShouldBe(ExecutionErrorCodes.ProviderUnavailable);
        var replyStep = await harness.Db.ExecutionSteps.SingleAsync(row => row.ExecutionId == first.ExecutionId && row.Kind == ExecutionStepKinds.Reply);
        replyStep.Status.ShouldBe(ExecutionStepStatuses.Skipped);
        var toolCallEndedAt = failedStep.EndedAt;
        var toolCallKey = failedStep.IdempotencyKey;
        (await harness.Db.LlmCalls.CountAsync(row => row.ExecutionId == first.ExecutionId)).ShouldBe(3);
        (await harness.Db.Executions.SingleAsync(row => row.Id == first.ExecutionId)).CostUsd.ShouldBe(500m);

        // A worker job that drove the execution exhausts its attempts and is dead-lettered.
        await using var queueDb = new TriagentDbContext(new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(fixture.ConnectionString).Options,
            harness.TenantContext);
        var queue = new PostgresJobQueue(queueDb, harness.Time, new FixedDelayProvider());
        var jobId = await queue.EnqueueAsync(ReliabilityFixture.MockTenantId, RunExecutionJobHandler.Type,
            JsonSerializer.Serialize(new { executionId = first.ExecutionId }, WebJson), "corr-replay-partial", maxAttempts: 1);
        var doomedLease = await queue.ClaimNextAsync("worker-dead", TimeSpan.FromMinutes(2));
        doomedLease.ShouldNotBeNull();
        doomedLease.Id.ShouldBe(jobId);
        doomedLease.ReplayCount.ShouldBe(0);
        (await queue.AttachExecutionAsync(jobId, ReliabilityFixture.MockTenantId, first.ExecutionId)).ShouldBeTrue();
        var doomed = await queue.FailAsync(jobId, "worker-dead", "HandlerFailed");
        doomed.ShouldNotBeNull();
        doomed.DeadLettered.ShouldBeTrue();

        // The replay is requested through the audited admin endpoint.
        var adminId = Guid.Parse("d4d4d4d4-4444-4444-8444-d4d4d4d4d4d4");
        await using var api = await ReliabilityApiHost.StartAsync(fixture.ConnectionString, new ReliabilityTimeProvider(harness.Time.GetUtcNow()));
        using var admin = api.Client("Admin", ReliabilityFixture.MockTenantId, adminId);
        var replayResponse = await admin.PostAsync($"/admin/jobs/{jobId}/replay", null);
        replayResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await replayResponse.Content.ReadFromJsonAsync<AdminJobResponse>(WebJson))!.ReplayCount.ShouldBe(1);
        var replayAudit = await harness.Db.AuditEvents.AsNoTracking().SingleAsync(row => row.Action == "job.replayed" && row.EntityId == jobId.ToString());
        replayAudit.ActorId.ShouldBe(adminId.ToString());
        replayAudit.ExecutionId.ShouldBe(first.ExecutionId);
        replayAudit.CorrelationId.ShouldBe("corr-replay-partial");
        replayAudit.Summary.RootElement.GetProperty("previousStatus").GetString().ShouldBe("DeadLetter");
        replayAudit.Summary.RootElement.GetProperty("previousAttempts").GetInt32().ShouldBe(1);
        replayAudit.Summary.RootElement.GetProperty("previousLastError").GetString().ShouldBe("HandlerFailed");

        // The worker claims the replayed job and handles it as a replay of the recorded execution.
        var replayLease = await queue.ClaimNextAsync("worker-replay", TimeSpan.FromMinutes(2));
        replayLease.ShouldNotBeNull();
        replayLease.Id.ShouldBe(jobId);
        replayLease.Attempt.ShouldBe(1);
        replayLease.ReplayCount.ShouldBe(1);
        var handler = new RunExecutionJobHandler(orchestrator, NullLogger<RunExecutionJobHandler>.Instance, queue);
        await handler.HandleAsync(replayLease, CancellationToken.None);
        (await queue.CompleteAsync(jobId, "worker-replay")).ShouldBeTrue();

        // Compose now succeeds; Reply waits for approval, then completes on resume.
        var afterReplay = await GetExecutionAsync(harness.Db, first.ExecutionId);
        afterReplay.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        await ApprovePendingAsync(harness.Db, "helpdesk.add_reply");
        var resumed = await orchestrator.ResumeAsync(first.ExecutionId);
        resumed.Status.ShouldBe(ExecutionStatuses.Succeeded, $"execution error: {resumed.Error}");
        resumed.Outcome.ShouldBe(ExecutionOutcomes.Resolved);

        var execution = await harness.Db.Executions.SingleAsync(row => row.Id == first.ExecutionId);
        execution.Status.ShouldBe(ExecutionStatuses.Succeeded);
        execution.Outcome.ShouldBe(ExecutionOutcomes.Resolved);
        execution.Error.ShouldBeNull();
        execution.PromptTokens.ShouldBe(450);
        execution.CompletionTokens.ShouldBe(150);
        execution.CostUsd.ShouldBe(750m, "cost is reconciled from llm_calls: one row per logical call, including the failed compose row at zero cost");
        var steps = await harness.Db.ExecutionSteps.Where(row => row.ExecutionId == first.ExecutionId).OrderBy(row => row.Seq).ToListAsync();
        steps.ShouldAllBe(step => step.Status == ExecutionStepStatuses.Succeeded);
        var toolCallStep = steps.Single(step => step.Kind == ExecutionStepKinds.ToolCall);
        toolCallStep.EndedAt.ShouldBe(toolCallEndedAt, "the completed ToolCall step was not re-executed on replay");
        toolCallStep.IdempotencyKey.ShouldBe(toolCallKey);
        (await harness.Db.Tickets.SingleAsync(row => row.Id == ticket.Id)).Status.ShouldBe("Resolved");

        var calls = await harness.Db.LlmCalls.Where(row => row.ExecutionId == first.ExecutionId).ToListAsync();
        calls.Count.ShouldBe(4);
        calls.Count(row => row.Purpose == LlmPurposes.Classify).ShouldBe(1);
        calls.Count(row => row.Purpose == LlmPurposes.Plan).ShouldBe(1);
        calls.Count(row => row.Purpose == LlmPurposes.Compose).ShouldBe(2);
        calls.Count(row => row.Status == LlmCallStatuses.Error).ShouldBe(1);
        calls.Count(row => row.Status == LlmCallStatuses.Ok).ShouldBe(3);
        calls.Sum(row => row.CostUsd).ShouldBe(750m);
        scripted.Requests.Select(request => request.Purpose).ShouldBe(
            new[] { LlmPurposes.Classify, LlmPurposes.Plan, LlmPurposes.Compose, LlmPurposes.Compose });

        fixture.Mock.State.Orders(TenantSlug).Single(order => order.Id == orderId).Refunded.ShouldBe(10m,
            "replay must not execute the completed refund a second time");
        var storedTicket = fixture.Mock.State.Tickets(TenantSlug).Single(row => row.Id == mockTicket.Id);
        storedTicket.Replies.ShouldBe(["Your refund has been processed."]);
        fixture.Mock.State.DuplicateSuppressed.ShouldBe(0L);
        var idempotency = await harness.Db.IdempotencyRecords.AsNoTracking().ToListAsync();
        // One refund, one reply, and the two escalation housekeeping writes from the first failed attempt;
        // replay reused the preserved keys and added no new rows.
        idempotency.Count.ShouldBe(4);
        idempotency.ShouldAllBe(row => row.Status == ToolIdempotencyStatuses.Succeeded && row.Response != null);
        foreach (var toolName in new[] { "billing.issue_refund", "helpdesk.add_reply", "helpdesk.add_internal_note", "helpdesk.update_ticket" })
            idempotency.Count(row => row.ToolName == toolName).ShouldBe(1, $"tool '{toolName}' must have exactly one idempotency record");
        var approvals = await harness.Db.Approvals.Where(row => row.ExecutionId == first.ExecutionId).ToListAsync();
        approvals.Count.ShouldBe(2);
        approvals.ShouldAllBe(row => row.Status == "Approved");
        var storedJob = await harness.Db.JobQueue.AsNoTracking().SingleAsync(row => row.Id == jobId);
        storedJob.Status.ShouldBe(JobQueueStatuses.Succeeded);
        storedJob.ReplayCount.ShouldBe(1);
        storedJob.LastError.ShouldBeNull();
    }

    private static Task<Execution> GetExecutionAsync(TriagentDbContext db, Guid executionId) =>
        db.Executions.AsNoTracking().SingleAsync(row => row.Id == executionId);

    private static async Task ApprovePendingAsync(TriagentDbContext db, string? toolName = null)
    {
        var pending = await db.Approvals.Where(row => row.Status == "Pending" && (toolName == null || row.ToolName == toolName)).ToListAsync();
        pending.ShouldNotBeEmpty();
        foreach (var approval in pending)
        {
            approval.Status = "Approved";
            approval.DecidedByUserId = ApproverId;
            approval.DecidedAt = ReliabilityFixture.BaseTime;
        }
        await db.SaveChangesAsync();
    }

    private static JobQueueItem Job(Guid id, Guid tenantId, string status, string correlationId, DateTimeOffset createdAt,
        int attempts, string? lastError = null, DateTimeOffset? deadLetteredAt = null, Guid? executionId = null,
        int replayCount = 0, int maxReplays = 3) => new()
    {
        Id = id, TenantId = tenantId, Type = "RunExecution", Payload = JsonDocument.Parse("{}"), Status = status,
        RunAfter = createdAt, Attempts = attempts, MaxAttempts = 5, LastError = lastError, CorrelationId = correlationId,
        CreatedAt = createdAt, DeadLetteredAt = deadLetteredAt, ExecutionId = executionId, ReplayCount = replayCount, MaxReplays = maxReplays
    };

    private async Task DeleteTenantJobsAsync(Guid tenantId)
    {
        await using var db = new TriagentDbContext(new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(fixture.ConnectionString).Options);
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM job_queue WHERE tenant_id = {tenantId}");
    }

    private static async Task SeedOrchestratorPrerequisitesAsync(TriagentDbContext db)
    {
        var tenantId = ReliabilityFixture.MockTenantId;
        if (!await db.Agents.AnyAsync(row => row.TenantId == tenantId && row.IsDefault && row.IsEnabled))
        {
            db.Agents.Add(new Agent
            {
                Id = Guid.CreateVersion7(), TenantId = tenantId, Name = "Reliability Triage Agent",
                Description = "Synthetic reliability agent", SystemPrompt = "You are the synthetic support triage agent.",
                Model = "scripted-mock", Temperature = 0.2m, AllowedTools = [.. ToolRegistry.PlanEligibleNames],
                IsDefault = true, IsEnabled = true, Version = 1, UpdatedAt = ReliabilityFixture.BaseTime
            });
        }
        var existingPolicies = await db.ToolPolicies.Where(row => row.TenantId == tenantId).Select(row => row.ToolName).ToListAsync();
        foreach (var tool in ToolRegistry.All.Where(tool => !existingPolicies.Contains(tool.Name)))
        {
            db.ToolPolicies.Add(new ToolPolicy
            {
                Id = Guid.CreateVersion7(), TenantId = tenantId, ToolName = tool.Name, Enabled = true, UpdatedAt = ReliabilityFixture.BaseTime
            });
        }
        if (!await db.Users.AnyAsync(row => row.Id == ApproverId))
        {
            db.Users.Add(new User
            {
                Id = ApproverId, TenantId = tenantId, Email = "reliability-approver@example.test", DisplayName = "Synthetic Approver",
                PasswordHash = "synthetic-hash", Role = "Approver", IsActive = true, CreatedAt = ReliabilityFixture.BaseTime
            });
        }
        await db.SaveChangesAsync();
    }

    private static string ClassificationJson() => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["category"] = "billing_refund", ["priority"] = "normal", ["sentiment"] = "neutral", ["language"] = "en",
        ["confidence"] = 0.92, ["summary"] = "Refund request for a damaged mug", ["needs_human_reason"] = null
    });

    private static string PlanJson(string orderId) =>
        $$"""
        {"actions":[{"tool":"billing.issue_refund","args":{"order_id":"{{orderId}}","amount":10,"currency":"USD","reason_code":"damaged"},"rationale":"Refund the delivered order."}],"escalate":false,"escalation_reason":null,"confidence":0.9}
        """;

    private static string ComposeJson(string body) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["reply_subject"] = "Re: Your request", ["reply_body"] = body, ["internal_note"] = "Handled the request."
    });

    private sealed class EmptyKnowledgeBaseSearch : IKnowledgeBaseSearch
    {
        public Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<KnowledgeBaseHit>>([]);
    }

    private sealed class FixedDelayProvider : IRetryDelayProvider
    {
        public TimeSpan GetDelay(int failedAttempt) => TimeSpan.FromSeconds(5);
    }
}
