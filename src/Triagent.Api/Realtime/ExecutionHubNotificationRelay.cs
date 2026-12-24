using System.Threading.Channels;
using Npgsql;
using Triagent.Application.Orchestration;

namespace Triagent.Api.Realtime;

/// <summary>
/// Bridges worker-originated execution events into the API's SignalR hub. The Worker writes each event
/// with PostgreSQL NOTIFY on <see cref="ExecutionEventChannel.Name"/>; this hosted service LISTENs and
/// forwards the decoded envelope to the tenant group. The connection reconnects with a short delay if
/// PostgreSQL is unavailable or restarts; persisted execution state remains the source of truth.
/// </summary>
public sealed class ExecutionHubNotificationRelay(
    IConfiguration configuration,
    IExecutionEventPublisher publisher,
    ILogger<ExecutionHubNotificationRelay> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>Raised after LISTEN succeeds; used by integration tests to avoid timing guesses.</summary>
    public event Action? Listening;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => RunAsync(stoppingToken);

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        var connectionString = configuration.GetConnectionString("Triagent");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            logger.LogWarning("Execution event relay is disabled because ConnectionStrings:Triagent is not configured.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = new NpgsqlConnection(connectionString);
                var received = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
                connection.Notification += (_, args) => received.Writer.TryWrite(args.Payload);
                await connection.OpenAsync(stoppingToken);
                await using (var listen = new NpgsqlCommand($"LISTEN {ExecutionEventChannel.Name}", connection))
                    await listen.ExecuteNonQueryAsync(stoppingToken);
                Listening?.Invoke();

                while (!stoppingToken.IsCancellationRequested)
                {
                    var wait = connection.WaitAsync(stoppingToken);
                    await DispatchPendingAsync(received.Reader, stoppingToken);
                    await wait;
                    await DispatchPendingAsync(received.Reader, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Execution event relay connection failed ({ExceptionType}); retrying.", exception.GetType().Name);
                try { await Task.Delay(RetryDelay, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task DispatchPendingAsync(ChannelReader<string> reader, CancellationToken cancellationToken)
    {
        while (reader.TryRead(out var payload))
            await DispatchAsync(payload, cancellationToken);
    }

    public async Task DispatchAsync(string payload, CancellationToken cancellationToken = default)
    {
        if (!ExecutionEventMessage.TryParse(payload, out var message) || message is null)
        {
            logger.LogWarning("Ignoring malformed execution event payload.");
            return;
        }

        try
        {
            if (message.EventName == ExecutionEventNames.ExecutionUpdated)
            {
                await publisher.PublishExecutionUpdatedAsync(message.TenantId, message.ExecutionId,
                    message.Status!, message.Outcome ?? ExecutionOutcomes.None, cancellationToken);
            }
            else if (message.EventName == ExecutionEventNames.ApprovalRequested &&
                     message.ApprovalId is { } approvalId && message.ToolName is { } toolName)
            {
                await publisher.PublishApprovalRequestedAsync(message.TenantId, approvalId, message.ExecutionId, toolName, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Dispatching execution event failed ({ExceptionType}).", exception.GetType().Name);
        }
    }
}
