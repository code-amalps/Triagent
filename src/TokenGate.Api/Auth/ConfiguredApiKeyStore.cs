using Microsoft.Extensions.Options;
using TokenGate.Core.Auth;

namespace TokenGate.Api.Auth;

/// <summary>
/// Bootstrap key store backed by configuration. It exists so the gateway can be run and
/// tested before the database seed creates persisted keys.
/// </summary>
public sealed class ConfiguredApiKeyStore : IApiKeyStore
{
    private readonly Dictionary<string, GatewayPrincipal> _byHash = new(StringComparer.Ordinal);

    public ConfiguredApiKeyStore(IOptions<AuthOptions> options)
    {
        var auth = options.Value;

        if (!string.IsNullOrWhiteSpace(auth.DevTenantKey))
        {
            Add(auth.DevTenantKey, new GatewayPrincipal(
                KeyId: "dev-tenant",
                TenantId: auth.DevTenantId,
                TeamId: "dev-team",
                DefaultApp: "demo",
                IsAdmin: false,
                AllowLogging: true,
                KeyPrefix: ApiKeyHasher.Prefix(auth.DevTenantKey)));
        }

        if (!string.IsNullOrWhiteSpace(auth.DevAdminKey))
        {
            Add(auth.DevAdminKey, new GatewayPrincipal(
                KeyId: "dev-admin",
                TenantId: auth.DevTenantId,
                TeamId: "dev-team",
                DefaultApp: "demo",
                IsAdmin: true,
                AllowLogging: true,
                KeyPrefix: ApiKeyHasher.Prefix(auth.DevAdminKey)));
        }
    }

    public Task<GatewayPrincipal?> FindByHashAsync(string keyHash, CancellationToken cancellationToken) =>
        Task.FromResult(_byHash.GetValueOrDefault(keyHash));

    private void Add(string rawKey, GatewayPrincipal principal) =>
        _byHash[ApiKeyHasher.Hash(rawKey)] = principal;
}
