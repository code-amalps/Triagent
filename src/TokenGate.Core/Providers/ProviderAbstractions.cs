using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Core.Providers;

/// <summary>A single provider call, including the resolved deployment and gateway headers.</summary>
public sealed record ProviderCall(
    ChatRequest Request,
    DeploymentConfig Deployment,
    IReadOnlyDictionary<string, string> GatewayHeaders);

/// <summary>An upstream chat completion provider.</summary>
public interface IProvider
{
    /// <summary>The configuration value that selects this provider.</summary>
    string ProviderType { get; }

    /// <summary>Performs a non-streaming completion.</summary>
    Task<ChatCompletionResponse> CompleteAsync(ProviderCall call, CancellationToken cancellationToken);

    /// <summary>Streams completion chunks. The final chunk may carry usage.</summary>
    IAsyncEnumerable<ChatCompletionChunk> StreamAsync(ProviderCall call, CancellationToken cancellationToken);
}

/// <summary>Resolves providers by their configuration type.</summary>
public interface IProviderRegistry
{
    IProvider Get(string providerType);
}
