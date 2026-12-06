using Microsoft.Extensions.Options;
using TokenGate.Core.Configuration;
using TokenGate.Core.Resilience;
using TokenGate.Core.Routing;

namespace TokenGate.Api.Routing;

/// <summary>
/// Holds the routing configuration that is actually serving traffic. File configuration
/// changes hot-reload through <see cref="IOptionsMonitor{TOptions}"/>; admin updates replace
/// the in-memory config and bump the version.
/// </summary>
public sealed class RoutingConfigStore : IResilienceOptionsProvider, IDisposable
{
    private readonly ILogger<RoutingConfigStore> _logger;
    private readonly IDisposable? _subscription;

    private volatile RoutingOptions _current;
    private long _version;

    public RoutingConfigStore(IOptionsMonitor<RoutingOptions> monitor, ILogger<RoutingConfigStore> logger)
    {
        _logger = logger;
        _current = monitor.CurrentValue;
        _subscription = monitor.OnChange(next =>
        {
            if (next is null)
            {
                return;
            }

            _current = next;
            var version = Interlocked.Increment(ref _version);
            _logger.LogInformation("Routing configuration reloaded from file; version {Version}.", version);
        });
    }

    public RoutingOptions Current => _current;

    public long Version => Interlocked.Read(ref _version);

    ResilienceOptions IResilienceOptionsProvider.Current => _current.Resilience;

    /// <summary>Applies a validated configuration and records the supplied version.</summary>
    public long Apply(RoutingOptions next, long version)
    {
        next.NormalizeComparers();
        _current = next;
        Interlocked.Exchange(ref _version, Math.Max(version, Version));
        return Version;
    }

    public void Dispose() => _subscription?.Dispose();
}
