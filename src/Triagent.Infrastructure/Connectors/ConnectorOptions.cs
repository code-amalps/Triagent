namespace Triagent.Infrastructure.Connectors;

public sealed record ConnectorOptions(
    string Name,
    Uri BaseAddress,
    TimeSpan Timeout,
    bool AllowPrivateNetworks = false,
    int MaxRetries = 2);
