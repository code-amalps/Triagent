using FluentAssertions;
using TokenGate.Core.Configuration;
using TokenGate.Core.Resilience;

namespace TokenGate.Core.Tests;

public sealed class CircuitBreakerTests
{
    [Fact]
    public void The_circuit_opens_after_the_configured_number_of_failures()
    {
        var breaker = Create(threshold: 3);
        breaker.IsOpen("mock-small").Should().BeFalse();

        breaker.RecordFailure("mock-small");
        breaker.RecordFailure("mock-small");
        breaker.IsOpen("mock-small").Should().BeFalse();

        breaker.RecordFailure("mock-small");
        breaker.IsOpen("mock-small").Should().BeTrue();
    }

    [Fact]
    public void A_success_resets_the_failure_count()
    {
        var breaker = Create(threshold: 3);

        breaker.RecordFailure("mock-small");
        breaker.RecordFailure("mock-small");
        breaker.RecordSuccess("mock-small");
        breaker.RecordFailure("mock-small");
        breaker.RecordFailure("mock-small");

        breaker.IsOpen("mock-small").Should().BeFalse();
    }

    [Fact]
    public void The_circuit_recovers_after_the_cool_down()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var breaker = Create(threshold: 2, breakSeconds: 30, clock: clock);

        breaker.RecordFailure("mock-small");
        breaker.RecordFailure("mock-small");
        breaker.IsOpen("mock-small").Should().BeTrue();

        clock.Advance(TimeSpan.FromSeconds(29));
        breaker.IsOpen("mock-small").Should().BeTrue();

        clock.Advance(TimeSpan.FromSeconds(2));
        breaker.IsOpen("mock-small").Should().BeFalse();
    }

    [Fact]
    public void Circuits_are_isolated_per_deployment()
    {
        var breaker = Create(threshold: 1);

        breaker.RecordFailure("mock-small");

        breaker.IsOpen("mock-small").Should().BeTrue();
        breaker.IsOpen("mock-large").Should().BeFalse();
    }

    private static CircuitBreaker Create(int threshold, int breakSeconds = 30, TimeProvider? clock = null) =>
        new(
            new StaticResilienceOptionsProvider(new ResilienceOptions
            {
                CircuitFailureThreshold = threshold,
                CircuitBreakSeconds = breakSeconds
            }),
            clock ?? new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
}
