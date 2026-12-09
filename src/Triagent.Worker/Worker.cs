using System.Diagnostics;
using Triagent.Infrastructure.Telemetry;

namespace Triagent.Worker;

public class Worker(ILogger<Worker> logger, TimeProvider timeProvider, TriagentTelemetry telemetry) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            using var activity = telemetry.Activities.StartActivity("worker.heartbeat", ActivityKind.Internal);
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("Worker heartbeat at {time}", timeProvider.GetUtcNow());
            }
            await Task.Delay(TimeSpan.FromSeconds(30), timeProvider, stoppingToken);
        }
    }
}
