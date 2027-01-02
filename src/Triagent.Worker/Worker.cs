using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Triagent.Application.Jobs;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Telemetry;

namespace Triagent.Worker;

public sealed class Worker : BackgroundService
{
    private readonly IServiceScopeFactory scopeFactory;
    private readonly ILogger<Worker> logger;
    private readonly TimeProvider timeProvider;
    private readonly TriagentTelemetry telemetry;
    private readonly TimeSpan LeaseDuration;
    private readonly TimeSpan PollInterval;
    private readonly TimeSpan HeartbeatInterval;
    private readonly string workerId = $"worker-{Guid.CreateVersion7():N}";

    public Worker(IServiceScopeFactory scopeFactory, ILogger<Worker> logger, TimeProvider timeProvider,
        TriagentTelemetry telemetry, WorkerLeasePolicy? leasePolicy = null)
    {
        this.scopeFactory = scopeFactory;
        this.logger = logger;
        this.timeProvider = timeProvider;
        this.telemetry = telemetry;
        var policy = WorkerLeasePolicy.Validate(leasePolicy ?? WorkerLeasePolicy.Default);
        LeaseDuration = policy.LeaseDuration;
        HeartbeatInterval = policy.HeartbeatInterval;
        PollInterval = policy.PollInterval;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            JobLease? job;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                job = await scope.ServiceProvider.GetRequiredService<IJobQueue>()
                    .ClaimNextAsync(workerId, LeaseDuration, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError("Job queue claim failed ({ExceptionType}); worker will retry.", exception.GetType().Name);
                await Task.Delay(PollInterval, timeProvider, stoppingToken);
                continue;
            }

            if (job is null)
            {
                await Task.Delay(PollInterval, timeProvider, stoppingToken);
                continue;
            }

            await ProcessAsync(job, stoppingToken);
        }
    }

    private async Task ProcessAsync(JobLease job, CancellationToken stoppingToken)
    {
        using var activity = telemetry.Activities.StartActivity("worker.job", ActivityKind.Consumer);
        activity?.SetTag("job.id", job.Id);
        activity?.SetTag("job.type", job.Type);
        activity?.SetTag("tenant.id", job.TenantId);
        using var processingCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var heartbeatTask = KeepLeaseAliveAsync(job, processingCancellation);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var tenantScope = scope.ServiceProvider.GetRequiredService<IJobTenantScope>();
            using var tenant = tenantScope.Begin(job.TenantId);
            await scope.ServiceProvider.GetRequiredService<IJobProcessor>().ProcessAsync(job, processingCancellation.Token);
            processingCancellation.Cancel();
            await IgnoreCancellationAsync(heartbeatTask);
            await using var completeScope = scopeFactory.CreateAsyncScope();
            var completed = await completeScope.ServiceProvider.GetRequiredService<IJobQueue>()
                .CompleteAsync(job.Id, workerId, stoppingToken);
            if (!completed) logger.LogWarning("Job lease was lost before completion for {JobId} ({JobType}).", job.Id, job.Type);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            processingCancellation.Cancel();
            await IgnoreCancellationAsync(heartbeatTask);
        }
        catch (Exception exception)
        {
            processingCancellation.Cancel();
            await IgnoreCancellationAsync(heartbeatTask);
            try
            {
                await using var failScope = scopeFactory.CreateAsyncScope();
                var failure = await failScope.ServiceProvider.GetRequiredService<IJobQueue>()
                    .FailAsync(job.Id, workerId, SafeErrorCode(exception), stoppingToken);
                if (failure is null) logger.LogWarning("Job lease was lost before failure could be recorded for {JobId} ({JobType}).", job.Id, job.Type);
                else if (failure.DeadLettered) logger.LogError("Job {JobId} ({JobType}) reached its attempt limit and was dead-lettered.", job.Id, job.Type);
                else logger.LogWarning("Job {JobId} ({JobType}) failed and was queued for retry at {RunAfter}.", job.Id, job.Type, failure.RunAfter);
            }
            catch (Exception queueException)
            {
                logger.LogError("Job failure update failed for {JobId} ({ExceptionType}). The lease will expire and be reclaimed.", job.Id, queueException.GetType().Name);
            }
        }
    }

    private async Task KeepLeaseAliveAsync(JobLease job, CancellationTokenSource processingCancellation)
    {
        using var timer = new PeriodicTimer(HeartbeatInterval, timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(processingCancellation.Token))
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var alive = await scope.ServiceProvider.GetRequiredService<IJobQueue>()
                    .HeartbeatAsync(job.Id, workerId, LeaseDuration, processingCancellation.Token);
                if (!alive)
                {
                    processingCancellation.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (processingCancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            processingCancellation.Cancel();
            logger.LogError("Job heartbeat failed for {JobId} ({ExceptionType}).", job.Id, exception.GetType().Name);
        }
    }

    private static string SafeErrorCode(Exception exception) => exception is JobHandlerUnavailableException ? "HandlerUnavailable" : "HandlerFailed";

    private static async Task IgnoreCancellationAsync(Task task)
    {
        try { await task; }
        catch (OperationCanceledException) { }
    }
}

public interface IJobProcessor
{
    Task ProcessAsync(JobLease job, CancellationToken cancellationToken);
}

public interface IJobHandler
{
    string JobType { get; }
    Task HandleAsync(JobLease job, CancellationToken cancellationToken);
}

public sealed class JobProcessor(IEnumerable<IJobHandler> handlers) : IJobProcessor
{
    public Task ProcessAsync(JobLease job, CancellationToken cancellationToken)
    {
        var handler = handlers.SingleOrDefault(candidate => string.Equals(candidate.JobType, job.Type, StringComparison.Ordinal));
        return handler is null
            ? throw new JobHandlerUnavailableException(job.Type)
            : handler.HandleAsync(job, cancellationToken);
    }
}

public sealed class JobHandlerUnavailableException(string jobType)
    : Exception($"No worker handler is registered for job type '{jobType}'.")
{
    public string JobType { get; } = jobType;
}

public sealed class WorkerTenantContext(IJobTenantScope scope) : ITenantContext
{
    public Guid? TenantId => scope.TenantId;
}
