namespace Triagent.Application.Connectors;

public sealed record ConnectorRequest(
    HttpMethod Method,
    string RelativePath,
    ReadOnlyMemory<byte> Content = default,
    string? ContentType = null,
    IReadOnlyDictionary<string, string>? Headers = null);

public interface IConnector
{
    string Name { get; }
    Task<HttpResponseMessage> SendAsync(ConnectorRequest request, CancellationToken cancellationToken = default);
}

public interface IConnectorFactory
{
    IConnector Create(string name);
}
