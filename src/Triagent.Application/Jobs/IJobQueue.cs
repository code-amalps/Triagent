namespace Triagent.Application.Jobs;

public sealed record JobLease(Guid Id, Guid TenantId, string Type, string PayloadJson, string CorrelationId,
    int Attempt, int MaxAttempts, DateTimeOffset LockedUntil);

public sealed record JobFailureResult(bool Retried, bool DeadLettered, DateTimeOffset? RunAfter);

public interface IJobQueue
{
    Task<Guid> EnqueueAsync(Guid tenantId, string type, string payloadJson, string correlationId,
        int maxAttempts = 5, CancellationToken cancellationToken = default);
    Task<JobLease?> ClaimNextAsync(string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default);
    Task<bool> HeartbeatAsync(Guid jobId, string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default);
    Task<bool> CompleteAsync(Guid jobId, string workerId, CancellationToken cancellationToken = default);
    Task<JobFailureResult?> FailAsync(Guid jobId, string workerId, string safeErrorCode, CancellationToken cancellationToken = default);
}

public interface IRetryDelayProvider
{
    TimeSpan GetDelay(int failedAttempt);
}

public sealed class ExponentialRetryDelayProvider : IRetryDelayProvider
{
    public TimeSpan GetDelay(int failedAttempt)
    {
        if (failedAttempt < 1) throw new ArgumentOutOfRangeException(nameof(failedAttempt));
        var exponent = Math.Min(failedAttempt - 1, 10);
        var baseSeconds = Math.Min(3600d, 5d * Math.Pow(2, exponent));
        var jitteredSeconds = baseSeconds * (0.5d + Random.Shared.NextDouble());
        return TimeSpan.FromSeconds(Math.Min(3600d, jitteredSeconds));
    }
}
