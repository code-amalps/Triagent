using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Testcontainers.PostgreSql;
using Triagent.Api.Realtime;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Xunit;

namespace Triagent.IntegrationTests;

public sealed class ExecutionEventRelayTests
{
    [Fact]
    public async Task Worker_pg_notify_events_are_relayed_to_the_api_publisher_in_order()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:17-alpine")
            .WithDatabase("triagent_events")
            .WithUsername("triagent")
            .WithPassword("triagent_test_only")
            .Build();
        await postgres.StartAsync();

        var connectionString = postgres.GetConnectionString();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Triagent"] = connectionString
        }).Build();
        var publisher = new RecordingPublisher();
        var relay = new ExecutionHubNotificationRelay(configuration, publisher, NullLogger<ExecutionHubNotificationRelay>.Instance);
        var listening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        relay.Listening += () => listening.TrySetResult();

        using var stopping = new CancellationTokenSource();
        var runTask = relay.RunAsync(stopping.Token);
        try
        {
            await listening.Task.WaitAsync(TimeSpan.FromSeconds(30));

            var tenantId = Guid.NewGuid();
            var executionId = Guid.NewGuid();
            var approvalId = Guid.NewGuid();
            var options = new DbContextOptionsBuilder<TriagentDbContext>().UseNpgsql(connectionString).Options;
            await using (var db = new TriagentDbContext(options))
            {
                var pgPublisher = new PgNotifyExecutionEventPublisher(db);
                await pgPublisher.PublishExecutionUpdatedAsync(tenantId, executionId, "Running", "None");
                await pgPublisher.PublishApprovalRequestedAsync(tenantId, approvalId, executionId, "billing.issue_refund");
            }

            var first = await publisher.Updated.Task.WaitAsync(TimeSpan.FromSeconds(15));
            first.TenantId.ShouldBe(tenantId);
            first.ExecutionId.ShouldBe(executionId);
            first.Status.ShouldBe("Running");
            first.Outcome.ShouldBe("None");

            var approval = await publisher.Approvals.Task.WaitAsync(TimeSpan.FromSeconds(15));
            approval.TenantId.ShouldBe(tenantId);
            approval.ExecutionId.ShouldBe(executionId);
            approval.ApprovalId.ShouldBe(approvalId);
            approval.ToolName.ShouldBe("billing.issue_refund");
        }
        finally
        {
            stopping.Cancel();
            await runTask.WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    private sealed class RecordingPublisher : IExecutionEventPublisher
    {
        public TaskCompletionSource<RecordedUpdated> Updated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<RecordedApproval> Approvals { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task PublishExecutionUpdatedAsync(Guid tenantId, Guid executionId, string status, string outcome,
            CancellationToken cancellationToken = default)
        {
            Updated.TrySetResult(new RecordedUpdated(tenantId, executionId, status, outcome));
            return Task.CompletedTask;
        }

        public Task PublishApprovalRequestedAsync(Guid tenantId, Guid approvalId, Guid executionId, string toolName,
            CancellationToken cancellationToken = default)
        {
            Approvals.TrySetResult(new RecordedApproval(tenantId, approvalId, executionId, toolName));
            return Task.CompletedTask;
        }
    }

    private sealed record RecordedUpdated(Guid TenantId, Guid ExecutionId, string Status, string Outcome);
    private sealed record RecordedApproval(Guid TenantId, Guid ApprovalId, Guid ExecutionId, string ToolName);
}
