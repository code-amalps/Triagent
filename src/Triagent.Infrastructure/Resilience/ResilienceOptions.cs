namespace Triagent.Infrastructure.Resilience;

/// <summary>
/// Binds the "Resilience" configuration section: Resilience__ConnectorCircuitBreakerFailureThreshold,
/// Resilience__ConnectorCircuitBreakerBreakSeconds, Resilience__ConnectorRetryBaseDelayMs.
/// </summary>
public sealed class ResilienceOptions
{
    public const string SectionName = "Resilience";

    public int ConnectorCircuitBreakerFailureThreshold { get; set; } = 5;
    public int ConnectorCircuitBreakerBreakSeconds { get; set; } = 30;
    public int ConnectorRetryBaseDelayMs { get; set; } = 100;
}
