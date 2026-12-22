using Shouldly;
using Triagent.Application.Jobs;
using Xunit;

namespace Triagent.UnitTests;

public sealed class JobRetryPolicyTests
{
    [Fact]
    public void Exponential_retry_delay_applies_jitter_and_caps_backoff()
    {
        var policy = new ExponentialRetryDelayProvider();
        for (var attempt = 1; attempt <= 10; attempt++)
        {
            var delay = policy.GetDelay(attempt);
            delay.ShouldBeGreaterThan(TimeSpan.Zero);
            delay.ShouldBeLessThanOrEqualTo(TimeSpan.FromHours(1));
        }
    }

    [Fact]
    public void Exponential_retry_delay_requires_a_positive_attempt()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => new ExponentialRetryDelayProvider().GetDelay(0));
    }
}
