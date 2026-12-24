using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Triagent.Api.Jobs;
using Triagent.Api.Realtime;
using Triagent.Api.Resources;
using Triagent.Application.Jobs;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.UnitTests;

public sealed class ExecutionOrchestratorEventTests
{
    [Fact]
    public async Task Prepare_persists_queued_execution_steps_and_snapshot_without_running()
    {
        await using var harness = new OrchestratorHarness();
        var prepared = await harness.Orchestrator.PrepareAsync(harness.Ticket.Id, "corr-prepare-1", OrchestratorHarness.ApproverId,
            harness.Agent.Id, CancellationToken.None);

        prepared.Status.ShouldBe(ExecutionStatuses.Queued);
        prepared.Outcome.ShouldBe(ExecutionOutcomes.None);
        prepared.AwaitingApproval.ShouldBeFalse();
        var execution = await harness.ExecutionAsync(prepared.ExecutionId);
        execution.Status.ShouldBe(ExecutionStatuses.Queued);
        execution.StartedAt.ShouldBeNull();
        execution.CompletedAt.ShouldBeNull();
        execution.CorrelationId.ShouldBe("corr-prepare-1");
        execution.InitiatedByUserId.ShouldBe(OrchestratorHarness.ApproverId);
        execution.AgentId.ShouldBe(harness.Agent.Id);
        execution.AgentVersion.ShouldBe(3);
        execution.AgentConfigSnapshot.RootElement.GetProperty("agentId").GetGuid().ShouldBe(harness.Agent.Id);
        execution.AgentConfigSnapshot.RootElement.GetProperty("version").GetInt32().ShouldBe(3);
        var steps = await harness.StepsAsync(prepared.ExecutionId);
        steps.Select(step => step.Kind).ShouldBe(ExecutionStepKinds.All);
        steps.ShouldAllBe(step => step.Status == ExecutionStepStatuses.Pending);
        harness.ScriptedLlm.Requests.ShouldBeEmpty();
        harness.Tools.Calls.ShouldBeEmpty();
        (await harness.Db.Tickets.SingleAsync(row => row.Id == harness.Ticket.Id)).Status.ShouldBe("New");
        harness.Events.Updated.ShouldContain(item => item.ExecutionId == prepared.ExecutionId && item.Status == ExecutionStatuses.Queued &&
            item.Outcome == ExecutionOutcomes.None && item.TenantId == OrchestratorHarness.TenantId);
        harness.Events.Approvals.ShouldBeEmpty();

        // Agent selection: explicit enabled agent beats the default, unknown or disabled selections are refused,
        // and no selection falls back to the first enabled default agent.
        var secondary = harness.AddAgent(Guid.Parse("cccccccc-1111-4111-8111-cccccccccccc"), isDefault: false, isEnabled: true, version: 7);
        var explicitAgent = await harness.Orchestrator.PrepareAsync(harness.Ticket.Id, "corr-prepare-2", null, secondary.Id, CancellationToken.None);
        var explicitExecution = await harness.ExecutionAsync(explicitAgent.ExecutionId);
        explicitExecution.AgentId.ShouldBe(secondary.Id);
        explicitExecution.AgentVersion.ShouldBe(7);
        explicitExecution.AgentConfigSnapshot.RootElement.GetProperty("agentId").GetGuid().ShouldBe(secondary.Id);

        var disabled = harness.AddAgent(Guid.Parse("dddddddd-1111-4111-8111-dddddddddddd"), isDefault: false, isEnabled: false, version: 1);
        await Should.ThrowAsync<InvalidOperationException>(() =>
            harness.Orchestrator.PrepareAsync(harness.Ticket.Id, "corr-prepare-3", null, disabled.Id, CancellationToken.None));
        await Should.ThrowAsync<InvalidOperationException>(() =>
            harness.Orchestrator.PrepareAsync(harness.Ticket.Id, "corr-prepare-4", null, Guid.NewGuid(), CancellationToken.None));
        await Should.ThrowAsync<InvalidOperationException>(() =>
            harness.Orchestrator.PrepareAsync(Guid.NewGuid(), "corr-prepare-5", null, null, CancellationToken.None));

        var defaultPrepared = await harness.Orchestrator.PrepareAsync(harness.Ticket.Id, "corr-prepare-6", null, null, CancellationToken.None);
        (await harness.ExecutionAsync(defaultPrepared.ExecutionId)).AgentId.ShouldBe(harness.Agent.Id);

        var missingTenant = new OrchestratorHarness();
        await using (missingTenant)
        {
            missingTenant.TenantContext.TenantId = null;
            await Should.ThrowAsync<InvalidOperationException>(() =>
                missingTenant.Orchestrator.PrepareAsync(missingTenant.Ticket.Id, "corr-prepare-7", null, null, CancellationToken.None));
        }
    }

    [Fact]
    public async Task Start_publishes_lifecycle_and_approval_events_in_order()
    {
        await using var harness = new OrchestratorHarness();
        var paused = await harness.StartRefundPausedAsync("corr-events-1");
        harness.Events.Updated.Select(item => item.Status).ShouldBe(
            [ExecutionStatuses.Queued, ExecutionStatuses.Running, ExecutionStatuses.AwaitingApproval]);
        harness.Events.Updated.ShouldAllBe(item => item.ExecutionId == paused.ExecutionId && item.TenantId == OrchestratorHarness.TenantId);
        var refundApproval = harness.Events.Approvals.ShouldHaveSingleItem();
        refundApproval.ExecutionId.ShouldBe(paused.ExecutionId);
        refundApproval.ToolName.ShouldBe("billing.issue_refund");
        refundApproval.TenantId.ShouldBe(OrchestratorHarness.TenantId);

        await harness.DecideAsync(refundApproval.ApprovalId, "Approved", OrchestratorHarness.ApproverId);
        await harness.Orchestrator.ResumeAsync(paused.ExecutionId);
        harness.Events.Updated.Skip(3).Select(item => item.Status).ShouldBe([ExecutionStatuses.Running, ExecutionStatuses.AwaitingApproval]);
        var approvals = await harness.ApprovalsAsync(paused.ExecutionId);
        var replyApproval = approvals.Single(row => row.ToolName == "helpdesk.add_reply");
        harness.Events.Approvals.Count.ShouldBe(2);
        harness.Events.Approvals[1].ApprovalId.ShouldBe(replyApproval.Id);
        harness.Events.Approvals[1].ToolName.ShouldBe("helpdesk.add_reply");

        await harness.DecideAsync(replyApproval.Id, "Approved", OrchestratorHarness.ApproverId);
        var done = await harness.Orchestrator.ResumeAsync(paused.ExecutionId);
        done.Status.ShouldBe(ExecutionStatuses.Succeeded);
        harness.Events.Updated.Skip(5).Select(item => (item.Status, item.Outcome)).ShouldBe(
            [(ExecutionStatuses.Running, ExecutionOutcomes.None), (ExecutionStatuses.Succeeded, ExecutionOutcomes.Resolved)]);
    }

    [Fact]
    public async Task Event_publisher_failures_are_best_effort_and_do_not_fail_the_execution()
    {
        await using var harness = new OrchestratorHarness(eventPublisher: new ThrowingEventPublisher());
        var paused = await harness.StartRefundPausedAsync("corr-events-fail");
        paused.Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        (await harness.ExecutionAsync(paused.ExecutionId)).Status.ShouldBe(ExecutionStatuses.AwaitingApproval);
        (await harness.ApprovalsAsync(paused.ExecutionId)).ShouldHaveSingleItem().Status.ShouldBe("Pending");
    }

    [Fact]
    public async Task Running_execution_observes_cancellation_between_steps()
    {
        await using var harness = new OrchestratorHarness();
        var prepared = await harness.Orchestrator.PrepareAsync(harness.Ticket.Id, "corr-cancel-run");
        harness.ScriptedLlm.Enqueue(OrchestratorHarness.ClassificationJson("billing_refund", 0.92, "Refund request"), 100, 40, "scripted-mock");
        var cancelled = false;
        Exception? hookFailure = null;
        harness.LlmClient.BeforeCall = async (_, _) =>
        {
            if (cancelled) return;
            cancelled = true;
            try
            {
                await using var other = new OrchestratorTestDbContext(harness.DbOptions, harness.TenantContext);
                var row = await other.Executions.SingleAsync(execution => execution.Id == prepared.ExecutionId);
                row.Status = ExecutionStatuses.Cancelled;
                row.CompletedAt = harness.Time.GetUtcNow();
                await other.SaveChangesAsync();
            }
            catch (Exception exception)
            {
                hookFailure = exception;
            }
        };

        var result = await harness.Orchestrator.RunAsync(prepared.ExecutionId);
        hookFailure.ShouldBeNull();
        result.Status.ShouldBe(ExecutionStatuses.Cancelled);
        var steps = await harness.StepsAsync(prepared.ExecutionId);
        steps[0].Status.ShouldBe(ExecutionStepStatuses.Succeeded);
        steps.Skip(1).ShouldAllBe(step => step.Status == ExecutionStepStatuses.Pending);
        harness.ScriptedLlm.Requests.Count.ShouldBe(1);
        harness.Tools.Calls.ShouldBeEmpty();
    }

    private sealed class ThrowingEventPublisher : IExecutionEventPublisher
    {
        public Task PublishExecutionUpdatedAsync(Guid tenantId, Guid executionId, string status, string outcome,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("Synthetic publisher failure.");

        public Task PublishApprovalRequestedAsync(Guid tenantId, Guid approvalId, Guid executionId, string toolName,
            CancellationToken cancellationToken = default) => throw new InvalidOperationException("Synthetic publisher failure.");
    }
}

public sealed class RealtimeExecutionTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid OtherTenantId = Guid.Parse("66666666-2222-4333-8444-555555555555");
    private static readonly Guid ExecutionId = Guid.Parse("aaaaaaaa-2222-4333-8444-555555555555");
    private static readonly Guid ApprovalId = Guid.Parse("bbbbbbbb-2222-4333-8444-555555555555");

    [Fact]
    public void Execution_event_message_roundtrips_and_rejects_malformed_payloads()
    {
        var updated = ExecutionEventMessage.ExecutionUpdated(TenantId, ExecutionId, "Running", "None");
        ExecutionEventMessage.TryParse(updated.ToJson(), out var parsedUpdated).ShouldBeTrue();
        parsedUpdated.ShouldBe(updated);

        var approval = ExecutionEventMessage.ApprovalRequested(TenantId, ApprovalId, ExecutionId, "billing.issue_refund");
        ExecutionEventMessage.TryParse(approval.ToJson(), out var parsedApproval).ShouldBeTrue();
        parsedApproval.ShouldBe(approval);

        ExecutionEventMessage.TryParse("", out _).ShouldBeFalse();
        ExecutionEventMessage.TryParse("not-json", out _).ShouldBeFalse();
        ExecutionEventMessage.TryParse("""{"tenantId":"11111111-2222-4333-8444-555555555555","eventName":"ExecutionUpdated","executionId":"aaaaaaaa-2222-4333-8444-555555555555"}""", out _).ShouldBeFalse();
        ExecutionEventMessage.TryParse("""{"tenantId":"00000000-0000-0000-0000-000000000000","eventName":"ExecutionUpdated","executionId":"aaaaaaaa-2222-4333-8444-555555555555","status":"Running"}""", out _).ShouldBeFalse();
        ExecutionEventMessage.TryParse("""{"tenantId":"11111111-2222-4333-8444-555555555555","eventName":"ApprovalRequested","executionId":"aaaaaaaa-2222-4333-8444-555555555555","toolName":"billing.issue_refund"}""", out _).ShouldBeFalse();
        ExecutionEventMessage.TryParse("""{"tenantId":"11111111-2222-4333-8444-555555555555","eventName":"SomethingElse","executionId":"aaaaaaaa-2222-4333-8444-555555555555","status":"Running"}""", out _).ShouldBeFalse();

        // The envelope deliberately carries no prompt, ticket or customer content.
        var json = updated.ToJson();
        json.ShouldNotContain("prompt");
        json.ShouldNotContain("customer");
        var eventJson = JsonSerializer.Serialize(new ExecutionUpdatedEvent(ExecutionId, "Running", "None"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        eventJson.ShouldContain("\"executionId\"");
        eventJson.ShouldContain("\"status\":\"Running\"");
        var approvalJson = JsonSerializer.Serialize(new ApprovalRequestedEvent(ApprovalId, ExecutionId, "billing.issue_refund"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        approvalJson.ShouldContain("\"approvalId\"");
        approvalJson.ShouldContain("\"toolName\":\"billing.issue_refund\"");
    }

    [Fact]
    public async Task Hub_places_connections_in_their_own_tenant_group_and_rejects_missing_tenant()
    {
        var groups = new RecordingGroupManager();
        var hub = BuildHub(TenantId, groups);
        await hub.OnConnectedAsync();
        groups.Added.ShouldBe([( "conn-1", ExecutionEventGroups.Tenant(TenantId))]);
        groups.Added.ShouldNotContain(item => item.Group == ExecutionEventGroups.Tenant(OtherTenantId));

        var noTenantGroups = new RecordingGroupManager();
        var noTenantContext = new FakeHubCallerContext(new ClaimsPrincipal(new ClaimsIdentity()), "conn-2");
        var anonymous = new ExecutionHub { Context = noTenantContext, Groups = noTenantGroups };
        await anonymous.OnConnectedAsync();
        noTenantGroups.Added.ShouldBeEmpty();
        noTenantContext.Aborted.ShouldBeTrue();

        var badTenantGroups = new RecordingGroupManager();
        var badTenantContext = new FakeHubCallerContext(
            new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", "not-a-guid")], "test")), "conn-3");
        var invalid = new ExecutionHub { Context = badTenantContext, Groups = badTenantGroups };
        await invalid.OnConnectedAsync();
        badTenantGroups.Added.ShouldBeEmpty();
        badTenantContext.Aborted.ShouldBeTrue();

        // The hub exposes no client-callable methods that would allow choosing a group.
        typeof(ExecutionHub).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.DeclaredOnly).Select(method => method.Name).ShouldBe(["OnConnectedAsync"]);
    }

    private static ExecutionHub BuildHub(Guid? tenantId, RecordingGroupManager groups)
    {
        var claims = new List<Claim>();
        if (tenantId is { } id) claims.Add(new Claim("tid", id.ToString("D")));
        return new ExecutionHub
        {
            Context = new FakeHubCallerContext(new ClaimsPrincipal(new ClaimsIdentity(claims, "test")), "conn-1"),
            Groups = groups
        };
    }

    [Fact]
    public async Task SignalR_publisher_sends_to_the_tenant_group_with_contract_events()
    {
        var hubContext = new RecordingHubContext();
        var publisher = new SignalRExecutionEventPublisher(hubContext);
        await publisher.PublishExecutionUpdatedAsync(TenantId, ExecutionId, "Succeeded", "Resolved");
        await publisher.PublishApprovalRequestedAsync(TenantId, ApprovalId, ExecutionId, "billing.issue_refund");

        hubContext.Sent.Count.ShouldBe(2);
        var updated = hubContext.Sent[0];
        updated.Group.ShouldBe($"tenant:{TenantId:D}");
        updated.Method.ShouldBe(ExecutionEventNames.ExecutionUpdated);
        updated.Payload.ShouldBe(new ExecutionUpdatedEvent(ExecutionId, "Succeeded", "Resolved"));
        var approval = hubContext.Sent[1];
        approval.Group.ShouldBe($"tenant:{TenantId:D}");
        approval.Method.ShouldBe(ExecutionEventNames.ApprovalRequested);
        approval.Payload.ShouldBe(new ApprovalRequestedEvent(ApprovalId, ExecutionId, "billing.issue_refund"));
        hubContext.Sent.ShouldNotContain(item => item.Group == $"tenant:{OtherTenantId:D}");
    }

    [Fact]
    public async Task Access_token_query_is_accepted_only_for_the_executions_hub_path()
    {
        var hubContext = new DefaultHttpContext();
        hubContext.Request.Path = "/hubs/executions";
        hubContext.Request.QueryString = new QueryString("?id=connection-1&access_token=header.payload.signature");
        ExecutionHubAuthentication.ResolveAccessToken(hubContext).ShouldBe("header.payload.signature");

        var negotiate = new DefaultHttpContext();
        negotiate.Request.Path = "/hubs/executions/negotiate";
        negotiate.Request.QueryString = new QueryString("?access_token=header.payload.signature");
        ExecutionHubAuthentication.ResolveAccessToken(negotiate).ShouldBe("header.payload.signature");

        var otherPath = new DefaultHttpContext();
        otherPath.Request.Path = "/tickets";
        otherPath.Request.QueryString = new QueryString("?access_token=header.payload.signature");
        ExecutionHubAuthentication.ResolveAccessToken(otherPath).ShouldBeNull();

        var empty = new DefaultHttpContext();
        empty.Request.Path = "/hubs/executions";
        empty.Request.QueryString = new QueryString("?access_token=");
        ExecutionHubAuthentication.ResolveAccessToken(empty).ShouldBeNull();

        var messageContext = new MessageReceivedContext(hubContext, new AuthenticationScheme("Bearer", null, typeof(NoopHandler)),
            new JwtBearerOptions());
        await ExecutionHubAuthentication.OnMessageReceived(messageContext);
        messageContext.Token.ShouldBe("header.payload.signature");

        var clearedContext = new DefaultHttpContext();
        clearedContext.Request.Path = "/tickets";
        clearedContext.Request.QueryString = new QueryString("?access_token=header.payload.signature");
        var otherMessageContext = new MessageReceivedContext(clearedContext, new AuthenticationScheme("Bearer", null, typeof(NoopHandler)),
            new JwtBearerOptions());
        await ExecutionHubAuthentication.OnMessageReceived(otherMessageContext);
        otherMessageContext.Token.ShouldBeNull();

        var existing = new JwtBearerEvents { OnTokenValidated = _ => Task.CompletedTask };
        var merged = ExecutionHubAuthentication.PrependTo(existing);
        merged.OnMessageReceived.ShouldNotBeNull();
        merged.OnTokenValidated.ShouldNotBeNull();
        var original = existing.OnTokenValidated!;
        merged.OnTokenValidated.ShouldBeSameAs(original);
        var mergedContext = new MessageReceivedContext(hubContext, new AuthenticationScheme("Bearer", null, typeof(NoopHandler)), new JwtBearerOptions());
        await merged.OnMessageReceived(mergedContext);
        mergedContext.Token.ShouldBe("header.payload.signature");

        var created = ExecutionHubAuthentication.PrependTo(null);
        created.OnMessageReceived.ShouldNotBeNull();
        created.OnTokenValidated.ShouldNotBeNull();
    }

    [Fact]
    public async Task Relay_dispatches_valid_payloads_to_the_publisher_and_ignores_malformed_ones()
    {
        var publisher = new RecordingExecutionEventPublisher();
        var relay = new ExecutionHubNotificationRelay(new ConfigurationBuilder().Build(), publisher,
            NullLogger<ExecutionHubNotificationRelay>.Instance);

        await relay.DispatchAsync(ExecutionEventMessage.ExecutionUpdated(TenantId, ExecutionId, "Running", "None").ToJson());
        await relay.DispatchAsync(ExecutionEventMessage.ApprovalRequested(TenantId, ApprovalId, ExecutionId, "billing.issue_refund").ToJson());
        await relay.DispatchAsync("not-json");
        await relay.DispatchAsync("""{"tenantId":"11111111-2222-4333-8444-555555555555","eventName":"Unknown","executionId":"aaaaaaaa-2222-4333-8444-555555555555"}""");

        publisher.Updated.ShouldHaveSingleItem().ShouldBe(new RecordedExecutionUpdated(TenantId, ExecutionId, "Running", "None"));
        publisher.Approvals.ShouldHaveSingleItem().ShouldBe(new RecordedApprovalRequested(TenantId, ApprovalId, ExecutionId, "billing.issue_refund"));
    }

    [Fact]
    public async Task Relay_without_connection_string_stops_immediately()
    {
        var relay = new ExecutionHubNotificationRelay(new ConfigurationBuilder().Build(), new RecordingExecutionEventPublisher(),
            NullLogger<ExecutionHubNotificationRelay>.Instance);
        await relay.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
    }
}

public sealed class ExecutionRealtimeInfrastructureTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly Guid TicketId = Guid.Parse("cccccccc-2222-4333-8444-555555555555");

    [Fact]
    public async Task PgNotify_publisher_is_a_noop_under_inmemory_and_durable_scheduler_enqueues_ticket_run()
    {
        var tenantContext = new MutableTestTenantContext(TenantId);
        var options = new DbContextOptionsBuilder<TriagentDbContext>().UseInMemoryDatabase("pg-notify-" + Guid.NewGuid().ToString("N")).Options;
        await using var db = new OrchestratorTestDbContext(options, tenantContext);
        var publisher = new PgNotifyExecutionEventPublisher(db);
        await publisher.PublishExecutionUpdatedAsync(TenantId, Guid.NewGuid(), "Running", "None");
        await publisher.PublishApprovalRequestedAsync(TenantId, Guid.NewGuid(), Guid.NewGuid(), "billing.issue_refund");

        var jobs = new RecordingJobQueue();
        IIntakeRunScheduler scheduler = new DurableIntakeRunScheduler(jobs);
        await scheduler.EnqueueTicketRunAsync(TenantId, TicketId, "corr-webhook-1", CancellationToken.None);

        var job = jobs.Enqueued.ShouldHaveSingleItem();
        job.TenantId.ShouldBe(TenantId);
        job.Type.ShouldBe("RunExecution");
        job.CorrelationId.ShouldBe("corr-webhook-1");
        using var payload = JsonDocument.Parse(job.PayloadJson);
        payload.RootElement.GetProperty("ticketId").GetGuid().ShouldBe(TicketId);
        payload.RootElement.TryGetProperty("executionId", out _).ShouldBeFalse();
    }

}

internal sealed class RecordingGroupManager : IGroupManager
{
    public List<(string ConnectionId, string Group)> Added { get; } = [];
    public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
    {
        Added.Add((connectionId, groupName));
        return Task.CompletedTask;
    }

    public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

internal sealed class FakeHubCallerContext(ClaimsPrincipal user, string connectionId) : HubCallerContext
{
    public override string ConnectionId { get; } = connectionId;
    public override ClaimsPrincipal User { get; } = user;
    public override string? UserIdentifier => null;
    public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
    public override IFeatureCollection Features { get; } = new FeatureCollection();
    public override CancellationToken ConnectionAborted { get; } = CancellationToken.None;
    public bool Aborted { get; private set; }
    public override void Abort() => Aborted = true;
}

internal sealed record RecordedHubSend(string Group, string Method, object? Payload);

internal sealed class RecordingHubContext : IHubContext<ExecutionHub>
{
    public RecordingHubClients Clients { get; } = new();
    public List<RecordedHubSend> Sent => Clients.Sent;
    IHubClients IHubContext<ExecutionHub>.Clients => Clients;
    public IGroupManager Groups => throw new NotSupportedException();
}

internal sealed class RecordingHubClients : IHubClients
{
    public List<RecordedHubSend> Sent { get; } = [];
    public IClientProxy All => throw new NotSupportedException();
    public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
    public IClientProxy Client(string connectionId) => throw new NotSupportedException();
    public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
    public IClientProxy Group(string groupName) => new RecordingClientProxy(groupName, Sent);
    public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
    public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
    public IClientProxy User(string userId) => throw new NotSupportedException();
    public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
}

internal sealed class RecordingClientProxy(string group, List<RecordedHubSend> sent) : IClientProxy
{
    public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
    {
        sent.Add(new RecordedHubSend(group, method, args.SingleOrDefault()));
        return Task.CompletedTask;
    }
}

internal sealed class NoopHandler : IAuthenticationRequestHandler
{
    public Task<bool> HandleRequestAsync() => Task.FromResult(false);
    public Task<AuthenticateResult> AuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    public Task ChallengeAsync(AuthenticationProperties? properties) => Task.CompletedTask;
    public Task ForbidAsync(AuthenticationProperties? properties) => Task.CompletedTask;
    public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context) => Task.CompletedTask;
}
