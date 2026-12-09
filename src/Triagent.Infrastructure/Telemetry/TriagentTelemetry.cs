using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Triagent.Infrastructure.Telemetry;

public sealed class TriagentTelemetry : IDisposable
{
    public const string InstrumentationName = "Triagent";

    public TriagentTelemetry()
    {
        Activities = new ActivitySource(InstrumentationName);
        Metrics = new Meter(InstrumentationName);
        HttpRequests = Metrics.CreateCounter<long>("triagent.http.requests");
    }

    public ActivitySource Activities { get; }

    public Meter Metrics { get; }

    public Counter<long> HttpRequests { get; }

    public void Dispose()
    {
        Activities.Dispose();
        Metrics.Dispose();
    }
}
