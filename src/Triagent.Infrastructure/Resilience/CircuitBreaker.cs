using Microsoft.Extensions.Logging;

namespace Triagent.Infrastructure.Resilience;

public sealed record CircuitBreakerOptions(int FailureThreshold = 5, TimeSpan? BreakDuration = null)
{
    public TimeSpan EffectiveBreakDuration => BreakDuration ?? TimeSpan.FromSeconds(30);
}

public enum CircuitState
{
    Closed,
    Open,
    HalfOpen
}

/// <summary>
/// Dependency-free circuit breaker used for outbound LLM provider and connector calls (M5-S03).
/// Consecutive transient failures open the circuit for a cooldown; after the cooldown one half-open
/// trial call is allowed through. A successful trial closes the circuit, a failed trial reopens it.
/// </summary>
public sealed class CircuitBreaker
{
    private readonly object _gate = new();
    private readonly TimeProvider _timeProvider;
    private readonly int _failureThreshold;
    private readonly TimeSpan _breakDuration;
    private readonly string _name;
    private readonly ILogger? _logger;
    private int _consecutiveFailures;
    private DateTimeOffset _openUntil;
    private bool _halfOpenTrialInFlight;
    private CircuitState _state = CircuitState.Closed;

    public CircuitBreaker(string name, CircuitBreakerOptions options, TimeProvider timeProvider, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (options.FailureThreshold < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "Circuit breaker failure threshold must be at least 1.");
        if (options.EffectiveBreakDuration <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "Circuit breaker break duration must be positive.");

        _name = name;
        _failureThreshold = options.FailureThreshold;
        _breakDuration = options.EffectiveBreakDuration;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public CircuitState State
    {
        get
        {
            lock (_gate)
            {
                if (_state == CircuitState.Open && _timeProvider.GetUtcNow() >= _openUntil)
                    return CircuitState.HalfOpen;
                return _state;
            }
        }
    }

    /// <summary>
    /// Returns false while the circuit is open and the cooldown has not elapsed, with the remaining delay.
    /// After the cooldown a single half-open trial is admitted.
    /// </summary>
    public bool TryEnter(out TimeSpan retryAfter)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            if (_state == CircuitState.Open)
            {
                if (now < _openUntil)
                {
                    retryAfter = _openUntil - now;
                    return false;
                }

                _state = CircuitState.HalfOpen;
                _halfOpenTrialInFlight = true;
                retryAfter = TimeSpan.Zero;
                _logger?.LogInformation("Circuit breaker {CircuitBreaker} half-open; allowing one trial call.", _name);
                return true;
            }

            if (_state == CircuitState.HalfOpen)
            {
                if (_halfOpenTrialInFlight)
                {
                    retryAfter = _breakDuration;
                    return false;
                }

                _halfOpenTrialInFlight = true;
                retryAfter = TimeSpan.Zero;
                return true;
            }

            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    public void RecordSuccess()
    {
        lock (_gate)
        {
            if (_state != CircuitState.Closed)
                _logger?.LogInformation("Circuit breaker {CircuitBreaker} closed after a successful call.", _name);
            _state = CircuitState.Closed;
            _consecutiveFailures = 0;
            _halfOpenTrialInFlight = false;
        }
    }

    public void RecordFailure()
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            if (_state == CircuitState.HalfOpen)
            {
                _state = CircuitState.Open;
                _openUntil = now + _breakDuration;
                _halfOpenTrialInFlight = false;
                _logger?.LogWarning("Circuit breaker {CircuitBreaker} reopened after a failed trial call.", _name);
                return;
            }

            _consecutiveFailures++;
            if (_consecutiveFailures >= _failureThreshold && _state == CircuitState.Closed)
            {
                _state = CircuitState.Open;
                _openUntil = now + _breakDuration;
                _logger?.LogWarning(
                    "Circuit breaker {CircuitBreaker} opened after {FailureCount} consecutive transient failures.",
                    _name, _consecutiveFailures);
            }
        }
    }

    /// <summary>Releases a half-open permit without recording a success or failure (for example caller cancellation).</summary>
    public void Abandon()
    {
        lock (_gate)
        {
            if (_state != CircuitState.HalfOpen) return;
            _state = CircuitState.Open;
            _openUntil = _timeProvider.GetUtcNow();
            _halfOpenTrialInFlight = false;
        }
    }
}
