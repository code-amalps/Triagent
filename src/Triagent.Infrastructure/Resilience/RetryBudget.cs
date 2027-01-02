using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Llm;

namespace Triagent.Infrastructure.Resilience;

/// <summary>
/// Deterministic upper bounds on the wall-clock duration of one outbound call including retries and maximum
/// jittered backoff. Used to reason about worker job leases: the worker renews its lease on a heartbeat, and
/// these bounds make the worst-case retry time explicit and testable (M5-S03 hardening).
/// </summary>
public static class RetryBudget
{
    public const int MaxRetries = 5;
    public const int MaxBackoffMs = 5_000;
    public const double LlmJitterMax = 1.25;
    public const double ConnectorJitterMax = 1.5;

    /// <summary>
    /// Worst case for one LLM HTTP call: one initial attempt, <c>MaxRetries</c> transient retries, and the single
    /// schema-fallback request, each bounded by <c>Timeout</c>, plus the maximum jittered backoff between attempts.
    /// </summary>
    public static TimeSpan WorstCaseLlmCall(LlmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var retries = Math.Clamp(options.MaxRetries, 0, MaxRetries);
        var attempts = retries + 2;
        var total = TimeSpan.FromTicks(options.Timeout.Ticks * attempts);
        long backoffMs = 0;
        for (var retry = 1; retry <= retries; retry++)
        {
            var baseMs = Math.Min(MaxBackoffMs, Math.Max(0, options.RetryBaseDelayMs) * (1 << Math.Min(retry - 1, 5)));
            backoffMs += (long)Math.Ceiling(baseMs * LlmJitterMax);
        }
        return total + TimeSpan.FromMilliseconds(backoffMs);
    }

    /// <summary>
    /// Worst case for one connector call: one initial attempt plus <c>MaxRetries</c> retries, each bounded by
    /// <c>Timeout</c>, plus the maximum jittered backoff between attempts.
    /// </summary>
    public static TimeSpan WorstCaseConnectorCall(ConnectorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var retries = Math.Clamp(options.MaxRetries, 0, MaxRetries);
        var attempts = retries + 1;
        var total = TimeSpan.FromTicks(options.Timeout.Ticks * attempts);
        long backoffMs = 0;
        for (var attempt = 0; attempt < retries; attempt++)
        {
            var baseMs = Math.Min(MaxBackoffMs, Math.Max(0, options.RetryBaseDelayMs) * (1 << Math.Min(attempt, 5)));
            backoffMs += (long)Math.Ceiling(baseMs * ConnectorJitterMax);
        }
        return total + TimeSpan.FromMilliseconds(backoffMs);
    }
}
