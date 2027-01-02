namespace Triagent.Application.Jobs;

public static class JobQueueStatuses
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Succeeded = "Succeeded";
    public const string Failed = "Failed";
    public const string DeadLetter = "DeadLetter";

    public static readonly IReadOnlyList<string> All = [Queued, Running, Succeeded, Failed, DeadLetter];
    public static readonly IReadOnlyList<string> Replayable = [DeadLetter, Failed];
}

public sealed record JobRecord(
    Guid Id,
    string Type,
    string Status,
    Guid? ExecutionId,
    string CorrelationId,
    int Attempts,
    int MaxAttempts,
    int ReplayCount,
    int MaxReplays,
    DateTimeOffset RunAfter,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? DeadLetteredAt,
    DateTimeOffset? LastReplayAt,
    DateTimeOffset? LockedUntil,
    string? LastError);

public sealed record JobPage(IReadOnlyList<JobRecord> Items, int Total, int Page, int PageSize);

public enum JobReplayOutcome
{
    Replayed,
    NotFound,
    InvalidState,
    ReplayLimitReached
}

public sealed record JobReplayResult(
    JobReplayOutcome Outcome,
    JobRecord? Job,
    string? PreviousStatus = null,
    int PreviousAttempts = 0,
    int PreviousReplayCount = 0,
    string? PreviousLastError = null,
    DateTimeOffset? PreviousDeadLetteredAt = null)
{
    public static JobReplayResult NotFound() => new(JobReplayOutcome.NotFound, null);
}

public sealed record JobLease(Guid Id, Guid TenantId, string Type, string PayloadJson, string CorrelationId,
    int Attempt, int MaxAttempts, DateTimeOffset LockedUntil, int ReplayCount = 0);

public sealed record JobFailureResult(bool Retried, bool DeadLettered, DateTimeOffset? RunAfter);

public interface IJobQueue
{
    Task<Guid> EnqueueAsync(Guid tenantId, string type, string payloadJson, string correlationId,
        int maxAttempts = 5, CancellationToken cancellationToken = default);
    Task<JobLease?> ClaimNextAsync(string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default);
    Task<bool> HeartbeatAsync(Guid jobId, string workerId, TimeSpan leaseDuration, CancellationToken cancellationToken = default);
    Task<bool> CompleteAsync(Guid jobId, string workerId, CancellationToken cancellationToken = default);
    Task<JobFailureResult?> FailAsync(Guid jobId, string workerId, string safeErrorCode, CancellationToken cancellationToken = default);

    /// <summary>Tenant-scoped admin listing of queue and dead-letter rows, newest first.</summary>
    Task<JobPage> ListAsync(Guid tenantId, string? status, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically re-queues a DeadLetter/Failed job for one more attempt up to its replay limit,
    /// preserving the previous attempt details in the returned result for audit linkage.
    /// </summary>
    Task<JobReplayResult> ReplayAsync(Guid tenantId, Guid jobId, CancellationToken cancellationToken = default);

    /// <summary>Links a running/queued job to the execution it drives for diagnostics and replay audit.</summary>
    Task<bool> AttachExecutionAsync(Guid jobId, Guid tenantId, Guid executionId, CancellationToken cancellationToken = default);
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
