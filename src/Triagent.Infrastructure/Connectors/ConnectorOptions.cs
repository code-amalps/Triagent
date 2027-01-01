namespace Triagent.Infrastructure.Connectors;

public sealed record ConnectorOptions(
    string Name,
    Uri BaseAddress,
    TimeSpan Timeout,
    bool AllowPrivateNetworks = false,
    int MaxRetries = 2,
    int CircuitBreakerFailureThreshold = 5,
    TimeSpan? CircuitBreakerBreakDuration = null,
    int RetryBaseDelayMs = 100)
{
    public TimeSpan BreakDuration => CircuitBreakerBreakDuration ?? TimeSpan.FromSeconds(30);
}
