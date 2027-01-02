using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Triagent.Application.Jobs;
using Triagent.Application.Orchestration;
using Triagent.Worker;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ExecutionJobHandlerTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid ExecutionId = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid TicketId = Guid.Parse("bbbbbbbb-1111-4111-8111-bbbbbbbbbbbb");
    private static readonly Guid UserId = Guid.Parse("99999999-1111-4111-8111-999999999999");

    [Fact]
    public void Handler_job_types_match_the_job_type_constraint()
    {
        var orchestrator = new RecordingOrchestrator();
        var run = new RunExecutionJobHandler(orchestrator, NullLogger<RunExecutionJobHandler>.Instance);
        var resume = new ResumeExecutionJobHandler(orchestrator, NullLogger<ResumeExecutionJobHandler>.Instance);

        run.JobType.ShouldBe("RunExecution");
        RunExecutionJobHandler.Type.ShouldBe("RunExecution");
        resume.JobType.ShouldBe("ResumeExecution");
        RunExecutionJobHandler.ResumeType.ShouldBe("ResumeExecution");
        run.JobType.ShouldNotBe(resume.JobType);
    }

    [Fact]
    public async Task Run_handler_starts_a_new_execution_from_ticket_payload()
    {
        var orchestrator = new RecordingOrchestrator();
        var handler = new RunExecutionJobHandler(orchestrator, NullLogger<RunExecutionJobHandler>.Instance);
        var job = Job("RunExecution", $$"""{"ticketId":"{{TicketId}}","initiatedByUserId":"{{UserId}}"}""", "corr-start");

        await handler.HandleAsync(job, CancellationToken.None);

        var start = orchestrator.Starts.ShouldHaveSingleItem();
        start.TicketId.ShouldBe(TicketId);
        start.CorrelationId.ShouldBe("corr-start");
        start.InitiatedByUserId.ShouldBe(UserId);
        orchestrator.Runs.ShouldBeEmpty();
        orchestrator.Resumes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Run_handler_accepts_camel_case_and_pascal_case_payload_properties()
    {
        var orchestrator = new RecordingOrchestrator();
        var handler = new RunExecutionJobHandler(orchestrator, NullLogger<RunExecutionJobHandler>.Instance);

        await handler.HandleAsync(Job("RunExecution", $$"""{"TicketId":"{{TicketId}}"}""", "corr-pascal"), CancellationToken.None);
        await handler.HandleAsync(Job("RunExecution", $$"""{"EXECUTIONID":"{{ExecutionId}}"}""", "corr-upper"), CancellationToken.None);

        orchestrator.Starts.ShouldHaveSingleItem().InitiatedByUserId.ShouldBeNull();
        orchestrator.Runs.ShouldHaveSingleItem().ExecutionId.ShouldBe(ExecutionId);
    }

    [Fact]
    public async Task Run_handler_runs_an_existing_execution_and_prefers_execution_id_over_ticket_id()
    {
        var orchestrator = new RecordingOrchestrator();
        var handler = new RunExecutionJobHandler(orchestrator, NullLogger<RunExecutionJobHandler>.Instance);
        var job = Job("RunExecution", $$"""{"executionId":"{{ExecutionId}}","ticketId":"{{TicketId}}"}""", "corr-run");

        await handler.HandleAsync(job, CancellationToken.None);

        orchestrator.Runs.ShouldHaveSingleItem().ExecutionId.ShouldBe(ExecutionId);
        orchestrator.Starts.ShouldBeEmpty();
        orchestrator.Resumes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"ticketId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"executionId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"ticketId":"not-a-guid"}""")]
    public async Task Run_handler_rejects_malformed_or_incomplete_payloads_without_calling_the_orchestrator(string payload)
    {
        var orchestrator = new RecordingOrchestrator();
        var handler = new RunExecutionJobHandler(orchestrator, NullLogger<RunExecutionJobHandler>.Instance);

        var exception = await Should.ThrowAsync<InvalidOperationException>(
            () => handler.HandleAsync(Job("RunExecution", payload, "corr-bad"), CancellationToken.None));

        exception.Message.ShouldContain("RunExecution job payload");
        orchestrator.Starts.ShouldBeEmpty();
        orchestrator.Runs.ShouldBeEmpty();
        orchestrator.Resumes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Resume_handler_resumes_the_requested_execution()
    {
        var orchestrator = new RecordingOrchestrator();
        var handler = new ResumeExecutionJobHandler(orchestrator, NullLogger<ResumeExecutionJobHandler>.Instance);
        var job = Job("ResumeExecution", $$"""{"executionId":"{{ExecutionId}}"}""", "corr-resume");

        await handler.HandleAsync(job, CancellationToken.None);

        orchestrator.Resumes.ShouldHaveSingleItem().ExecutionId.ShouldBe(ExecutionId);
        orchestrator.Starts.ShouldBeEmpty();
        orchestrator.Runs.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"ticketId":"bbbbbbbb-1111-4111-8111-bbbbbbbbbbbb"}""")]
    [InlineData("""{"executionId":"00000000-0000-0000-0000-000000000000"}""")]
    public async Task Resume_handler_requires_a_non_empty_execution_id(string payload)
    {
        var orchestrator = new RecordingOrchestrator();
        var handler = new ResumeExecutionJobHandler(orchestrator, NullLogger<ResumeExecutionJobHandler>.Instance);

        var exception = await Should.ThrowAsync<InvalidOperationException>(
            () => handler.HandleAsync(Job("ResumeExecution", payload, "corr-bad"), CancellationToken.None));

        exception.Message.ShouldContain("ResumeExecution job payload");
        orchestrator.Starts.ShouldBeEmpty();
        orchestrator.Runs.ShouldBeEmpty();
        orchestrator.Resumes.ShouldBeEmpty();
    }

    [Fact]
    public async Task Job_processor_dispatches_orchestration_and_expiry_job_types_and_rejects_unknown_types()
    {
        var orchestrator = new RecordingOrchestrator();
        var expiry = new RecordingExpiryHandler();
        IJobHandler[] handlers =
        [
            new RunExecutionJobHandler(orchestrator, NullLogger<RunExecutionJobHandler>.Instance),
            new ResumeExecutionJobHandler(orchestrator, NullLogger<ResumeExecutionJobHandler>.Instance),
            expiry
        ];
        var processor = new JobProcessor(handlers);

        await processor.ProcessAsync(Job("RunExecution", $$"""{"ticketId":"{{TicketId}}"}""", "corr-a"), CancellationToken.None);
        await processor.ProcessAsync(Job("RunExecution", $$"""{"executionId":"{{ExecutionId}}"}""", "corr-b"), CancellationToken.None);
        await processor.ProcessAsync(Job("ResumeExecution", $$"""{"executionId":"{{ExecutionId}}"}""", "corr-c"), CancellationToken.None);
        await processor.ProcessAsync(Job("ExpireApprovals", "{}", "corr-d"), CancellationToken.None);

        orchestrator.Starts.ShouldHaveSingleItem().CorrelationId.ShouldBe("corr-a");
        orchestrator.Runs.ShouldHaveSingleItem().ExecutionId.ShouldBe(ExecutionId);
        orchestrator.Resumes.ShouldHaveSingleItem().ExecutionId.ShouldBe(ExecutionId);
        expiry.Handled.ShouldHaveSingleItem().Type.ShouldBe("ExpireApprovals");

        var unknown = await Should.ThrowAsync<JobHandlerUnavailableException>(
            () => processor.ProcessAsync(Job("Other", "{}", "corr-e"), CancellationToken.None));
        unknown.JobType.ShouldBe("Other");
    }

    [Theory]
    [InlineData(1, 0, false)]
    [InlineData(2, 0, true)]
    [InlineData(1, 1, true)]
    public async Task Run_handler_replays_an_existing_execution_when_the_job_is_replayed_or_retried(
        int attempt, int replayCount, bool replayed)
    {
        var orchestrator = new RecordingOrchestrator();
        var queue = new RecordingJobQueue();
        var handler = new RunExecutionJobHandler(orchestrator, NullLogger<RunExecutionJobHandler>.Instance, queue);
        var job = Job("RunExecution", $$"""{"executionId":"{{ExecutionId}}"}""", "corr-replay", attempt, replayCount);

        await handler.HandleAsync(job, CancellationToken.None);

        if (replayed)
        {
            orchestrator.Replays.ShouldHaveSingleItem().ExecutionId.ShouldBe(ExecutionId);
            orchestrator.Runs.ShouldBeEmpty();
        }
        else
        {
            orchestrator.Runs.ShouldHaveSingleItem().ExecutionId.ShouldBe(ExecutionId);
            orchestrator.Replays.ShouldBeEmpty();
        }
        orchestrator.Starts.ShouldBeEmpty();
        orchestrator.Resumes.ShouldBeEmpty();
        queue.Attachments.ShouldAllBe(item => item.JobId == job.Id && item.TenantId == TenantId && item.ExecutionId == ExecutionId);
        queue.Attachments.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Run_handler_resolves_an_existing_ticket_execution_and_replays_or_resumes_it_instead_of_starting_again()
    {
        var orchestrator = new RecordingOrchestrator { ExistingByTicket = new ExecutionRunResult(ExecutionId, TicketId, ExecutionStatuses.Failed, ExecutionOutcomes.Escalated, false) };
        var queue = new RecordingJobQueue();
        var handler = new RunExecutionJobHandler(orchestrator, NullLogger<RunExecutionJobHandler>.Instance, queue);

        await handler.HandleAsync(Job("RunExecution", $$"""{"ticketId":"{{TicketId}}","initiatedByUserId":"{{UserId}}"}""", "corr-existing"), CancellationToken.None);
        orchestrator.Runs.ShouldHaveSingleItem().ExecutionId.ShouldBe(ExecutionId);
        orchestrator.Starts.ShouldBeEmpty();
        orchestrator.Replays.ShouldBeEmpty();

        await handler.HandleAsync(Job("RunExecution", $$"""{"ticketId":"{{TicketId}}"}""", "corr-existing", attempt: 1, replayCount: 1), CancellationToken.None);
        orchestrator.Replays.ShouldHaveSingleItem().ExecutionId.ShouldBe(ExecutionId);
        orchestrator.Starts.ShouldBeEmpty();
        queue.Attachments.Count.ShouldBe(2);
        queue.Attachments.ShouldAllBe(item => item.TenantId == TenantId && item.ExecutionId == ExecutionId);
    }

    [Theory]
    [InlineData(1, 0, false)]
    [InlineData(2, 0, true)]
    [InlineData(1, 1, true)]
    public async Task Resume_handler_replays_a_replayed_or_retried_job_and_attaches_the_execution(
        int attempt, int replayCount, bool replayed)
    {
        var orchestrator = new RecordingOrchestrator();
        var queue = new RecordingJobQueue();
        var handler = new ResumeExecutionJobHandler(orchestrator, NullLogger<ResumeExecutionJobHandler>.Instance, queue);
        var job = Job("ResumeExecution", $$"""{"executionId":"{{ExecutionId}}"}""", "corr-resume", attempt, replayCount);

        await handler.HandleAsync(job, CancellationToken.None);

        if (replayed)
        {
            orchestrator.Replays.ShouldHaveSingleItem().ExecutionId.ShouldBe(ExecutionId);
            orchestrator.Resumes.ShouldBeEmpty();
        }
        else
        {
            orchestrator.Resumes.ShouldHaveSingleItem().ExecutionId.ShouldBe(ExecutionId);
            orchestrator.Replays.ShouldBeEmpty();
        }
        orchestrator.Starts.ShouldBeEmpty();
        orchestrator.Runs.ShouldBeEmpty();
        queue.Attachments.Count.ShouldBe(2);
        queue.Attachments.ShouldAllBe(item => item.JobId == job.Id && item.TenantId == TenantId && item.ExecutionId == ExecutionId);
    }

    private sealed class RecordingJobQueue : IJobQueue
    {
        public List<(Guid JobId, Guid TenantId, Guid ExecutionId)> Attachments { get; } = [];

        public Task<Guid> EnqueueAsync(Guid tenantId, string type, string payloadJson, string correlationId,
            int maxAttempts = 5, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<JobLease?> ClaimNextAsync(string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<bool> HeartbeatAsync(Guid jobId, string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<bool> CompleteAsync(Guid jobId, string workerId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<JobFailureResult?> FailAsync(Guid jobId, string workerId, string safeErrorCode, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<JobPage> ListAsync(Guid tenantId, string? status, int page, int pageSize, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<JobReplayResult> ReplayAsync(Guid tenantId, Guid jobId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> AttachExecutionAsync(Guid jobId, Guid tenantId, Guid executionId, CancellationToken cancellationToken = default)
        {
            Attachments.Add((jobId, tenantId, executionId));
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingExpiryHandler : IJobHandler
    {
        public string JobType => ExpireApprovalsJobHandler.Type;
        public List<JobLease> Handled { get; } = [];

        public Task HandleAsync(JobLease job, CancellationToken cancellationToken)
        {
            Handled.Add(job);
            return Task.CompletedTask;
        }
    }

    private static JobLease Job(string type, string payloadJson, string correlationId, int attempt = 1, int replayCount = 0) =>
        new(Guid.Parse("cccccccc-1111-4111-8111-cccccccccccc"), TenantId, type, payloadJson, correlationId, attempt, 5,
            DateTimeOffset.Parse("2026-12-23T00:00:00Z"), replayCount);

    private sealed class RecordingOrchestrator : IExecutionOrchestrator
    {
        public List<(Guid TicketId, string? CorrelationId, Guid? InitiatedByUserId, CancellationToken CancellationToken)> Starts { get; } = [];
        public List<(Guid ExecutionId, CancellationToken CancellationToken)> Runs { get; } = [];
        public List<(Guid ExecutionId, CancellationToken CancellationToken)> Resumes { get; } = [];
        public List<(Guid ExecutionId, CancellationToken CancellationToken)> Replays { get; } = [];
        public ExecutionRunResult? ExistingByTicket { get; set; }

        public Task<ExecutionRunResult> PrepareAsync(Guid ticketId, string? correlationId = null, Guid? initiatedByUserId = null,
            Guid? agentId = null, CancellationToken cancellationToken = default) => Task.FromResult(Result());

        public Task<ExecutionRunResult> StartAsync(Guid ticketId, string? correlationId = null, Guid? initiatedByUserId = null,
            CancellationToken cancellationToken = default)
        {
            Starts.Add((ticketId, correlationId, initiatedByUserId, cancellationToken));
            return Task.FromResult(Result());
        }

        public Task<ExecutionRunResult> RunAsync(Guid executionId, CancellationToken cancellationToken = default)
        {
            Runs.Add((executionId, cancellationToken));
            return Task.FromResult(Result());
        }

        public Task<ExecutionRunResult> ResumeAsync(Guid executionId, CancellationToken cancellationToken = default)
        {
            Resumes.Add((executionId, cancellationToken));
            return Task.FromResult(Result());
        }

        public Task<ExecutionRunResult?> FindByTicketAsync(Guid ticketId, string correlationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ExistingByTicket);

        public Task<ExecutionRunResult> ReplayAsync(Guid executionId, CancellationToken cancellationToken = default)
        {
            Replays.Add((executionId, cancellationToken));
            return Task.FromResult(Result());
        }

        private static ExecutionRunResult Result() =>
            new(ExecutionId, TicketId, ExecutionStatuses.Running, ExecutionOutcomes.None, false);
    }
}
