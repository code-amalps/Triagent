using Microsoft.Extensions.Configuration;

namespace Triagent.Worker;

/// <summary>
/// Worker job-lease policy (docs/03, docs/11). A claimed job is leased for <see cref="LeaseDuration"/> and the
/// worker renews the lease every <see cref="HeartbeatInterval"/> while the job is running. Lease renewal is what
/// keeps worst-case LLM and connector retry durations (which may span several minutes) from losing job ownership,
/// so validation fails fast when the heartbeat cannot renew the lease before it expires.
/// </summary>
public sealed record WorkerLeasePolicy(TimeSpan LeaseDuration, TimeSpan HeartbeatInterval, TimeSpan PollInterval)
{
    public static readonly TimeSpan MaxLeaseDuration = TimeSpan.FromHours(1);

    public static WorkerLeasePolicy Default { get; } = Validate(new WorkerLeasePolicy(
        TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1)));

    /// <summary>True when the heartbeat renews the lease before expiry (the job is kept alive while work runs).</summary>
    public bool RenewsLeaseBeforeExpiry => HeartbeatInterval > TimeSpan.Zero && HeartbeatInterval * 2 <= LeaseDuration;

    /// <summary>
    /// Binds Worker__LeaseSeconds, Worker__HeartbeatSeconds and Worker__PollSeconds (defaults 120/30/1) and
    /// validates them, so worker startup fails fast when configuration cannot renew a lease before it expires.
    /// </summary>
    public static WorkerLeasePolicy FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var leaseSeconds = configuration.GetValue("Worker:LeaseSeconds", 120);
        var heartbeatSeconds = configuration.GetValue("Worker:HeartbeatSeconds", 30);
        var pollSeconds = configuration.GetValue("Worker:PollSeconds", 1);
        if (leaseSeconds is < 1 or > 86_400) throw new InvalidOperationException("Worker lease seconds must be between 1 and 86400.");
        if (heartbeatSeconds is < 1 or > 86_400) throw new InvalidOperationException("Worker heartbeat seconds must be between 1 and 86400.");
        if (pollSeconds is < 1 or > 3600) throw new InvalidOperationException("Worker poll seconds must be between 1 and 3600.");
        return Validate(new WorkerLeasePolicy(TimeSpan.FromSeconds(leaseSeconds), TimeSpan.FromSeconds(heartbeatSeconds), TimeSpan.FromSeconds(pollSeconds)));
    }

    public static WorkerLeasePolicy Validate(WorkerLeasePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.LeaseDuration <= TimeSpan.Zero || policy.LeaseDuration > MaxLeaseDuration)
            throw new InvalidOperationException("Worker lease duration must be greater than zero and no longer than one hour.");
        if (policy.HeartbeatInterval <= TimeSpan.Zero)
            throw new InvalidOperationException("Worker heartbeat interval must be positive.");
        if (policy.HeartbeatInterval * 2 > policy.LeaseDuration)
            throw new InvalidOperationException("Worker heartbeat interval must be at most half the lease duration (shorter than the lease duration) so a running job renews its lease before expiry even after a missed renewal.");
        if (policy.PollInterval <= TimeSpan.Zero)
            throw new InvalidOperationException("Worker poll interval must be positive.");
        return policy;
    }
}
