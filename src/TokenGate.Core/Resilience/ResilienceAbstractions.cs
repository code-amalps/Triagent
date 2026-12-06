using System.Collections.Concurrent;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;
using TokenGate.Core.Routing;

namespace TokenGate.Core.Resilience;

/// <summary>Supplies the live resilience tuning so admin updates apply without a restart.</summary>
public interface IResilienceOptionsProvider
{
    ResilienceOptions Current { get; }
}

/// <summary>A simple options provider used by tests and hosts that do not hot reload.</summary>
public sealed class StaticResilienceOptionsProvider : IResilienceOptionsProvider
{
    public StaticResilienceOptionsProvider(ResilienceOptions options) => Current = options;

    public ResilienceOptions Current { get; }
}

/// <summary>
/// Per-deployment circuit breaker with an injectable clock. After the configured number of
/// consecutive failures the circuit opens for a cool-down; once the cool-down elapses the next
/// request is allowed through as a trial.
/// </summary>
public sealed class CircuitBreaker
{
    private readonly IResilienceOptionsProvider _options;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, CircuitState> _states =
        new(StringComparer.OrdinalIgnoreCase);

    public CircuitBreaker(IResilienceOptionsProvider options, TimeProvider? time = null)
    {
        _options = options;
        _time = time ?? TimeProvider.System;
    }

    public bool IsOpen(string deployment)
    {
        if (!_states.TryGetValue(deployment, out var state))
        {
            return false;
        }

        lock (state)
        {
            if (state.OpenedAt is null)
            {
                return false;
            }

            var breakDuration = TimeSpan.FromSeconds(Math.Max(1, _options.Current.CircuitBreakSeconds));
            if (_time.GetUtcNow() - state.OpenedAt.Value < breakDuration)
            {
                return true;
            }

            // Cool-down elapsed: allow a trial request.
            state.OpenedAt = null;
            state.Failures = 0;
            return false;
        }
    }

    public void RecordSuccess(string deployment)
    {
        var state = _states.GetOrAdd(deployment, _ => new CircuitState());
        lock (state)
        {
            state.Failures = 0;
            state.OpenedAt = null;
        }
    }

    public void RecordFailure(string deployment)
    {
        var state = _states.GetOrAdd(deployment, _ => new CircuitState());
        lock (state)
        {
            if (state.OpenedAt is not null)
            {
                return;
            }

            state.Failures++;
            if (state.Failures >= Math.Max(1, _options.Current.CircuitFailureThreshold))
            {
                state.OpenedAt = _time.GetUtcNow();
            }
        }
    }

    private sealed class CircuitState
    {
        public int Failures { get; set; }

        public DateTimeOffset? OpenedAt { get; set; }
    }
}

/// <summary>The response plus the decision that actually served it.</summary>
public sealed record ProviderCompletion(ChatCompletionResponse Response, RouteDecision Decision);

/// <summary>
/// Mutable state shared with a streaming caller so response headers and metering can use the
/// deployment that actually served the stream after fallback.
/// </summary>
public sealed class StreamExecutionState
{
    public string? ServedDeployment { get; set; }

    public string? FallbackFrom { get; set; }

    public string? RouteReason { get; set; }

    public string? Variant { get; set; }

    public RouteDecision? Decision { get; set; }
}

/// <summary>Executes provider calls with timeout, retry and fallback across a route's candidates.</summary>
public interface IProviderExecutor
{
    Task<ProviderCompletion> CompleteAsync(
        RouteDecision decision,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken);

    IAsyncEnumerable<ChatCompletionChunk> StreamAsync(
        RouteDecision decision,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers,
        StreamExecutionState state,
        CancellationToken cancellationToken);
}
