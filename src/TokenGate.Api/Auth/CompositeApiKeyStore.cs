using TokenGate.Core.Auth;
using TokenGate.Persistence.Auth;

namespace TokenGate.Api.Auth;

/// <summary>
/// Checks bootstrap configuration keys first (fast and independent of the database), then
/// database-backed keys. This keeps development working even when the database is down.
/// </summary>
public sealed class CompositeApiKeyStore : IApiKeyStore
{
    private readonly ConfiguredApiKeyStore _configured;
    private readonly EfApiKeyStore _database;

    public CompositeApiKeyStore(ConfiguredApiKeyStore configured, EfApiKeyStore database)
    {
        _configured = configured;
        _database = database;
    }

    public async Task<GatewayPrincipal?> FindByHashAsync(string keyHash, CancellationToken cancellationToken)
    {
        var configured = await _configured.FindByHashAsync(keyHash, cancellationToken);
        return configured ?? await _database.FindByHashAsync(keyHash, cancellationToken);
    }
}
