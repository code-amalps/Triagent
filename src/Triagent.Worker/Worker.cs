namespace Triagent.Worker;

public class Worker(ILogger<Worker> logger, TimeProvider timeProvider) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("Worker heartbeat at {time}", timeProvider.GetUtcNow());
            }
            await Task.Delay(TimeSpan.FromSeconds(30), timeProvider, stoppingToken);
        }
    }
}
