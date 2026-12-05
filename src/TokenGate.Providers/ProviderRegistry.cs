using TokenGate.Core.Errors;
using TokenGate.Core.Providers;

namespace TokenGate.Providers;

/// <summary>Resolves the configured provider adapters.</summary>
public sealed class ProviderRegistry : IProviderRegistry
{
    private readonly Dictionary<string, IProvider> _providers;

    public ProviderRegistry(IEnumerable<IProvider> providers)
    {
        _providers = providers.ToDictionary(p => p.ProviderType, StringComparer.OrdinalIgnoreCase);
    }

    public IProvider Get(string providerType)
    {
        if (_providers.TryGetValue(providerType, out var provider))
        {
            return provider;
        }

        throw new GatewayException(
            $"Provider '{providerType}' is not configured.",
            500,
            "server_error",
            "provider_not_configured");
    }
}
