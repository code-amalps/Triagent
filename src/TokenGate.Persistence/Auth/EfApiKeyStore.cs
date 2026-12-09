using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TokenGate.Core.Auth;

namespace TokenGate.Persistence.Auth;

/// <summary>Resolves gateway keys stored in the database, with a short-lived positive cache.</summary>
public sealed class EfApiKeyStore : IApiKeyStore
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EfApiKeyStore> _logger;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);

    public EfApiKeyStore(IServiceScopeFactory scopeFactory, ILogger<EfApiKeyStore> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task<GatewayPrincipal?> FindByHashAsync(string keyHash, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(keyHash, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return cached.Principal;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
            var key = await db.ApiKeys
                .AsNoTracking()
                .Where(x => x.KeyHash == keyHash && x.RevokedAt == null)
                .Select(x => new GatewayPrincipal(
                    x.Id,
                    x.TenantId,
                    x.TeamId,
                    x.DefaultApp,
                    x.IsAdmin,
                    x.AllowLogging,
                    x.KeyPrefix,
                    x.IsViewer))
                .FirstOrDefaultAsync(cancellationToken);

            if (key is not null)
            {
                _cache[keyHash] = new CacheEntry(key, DateTimeOffset.UtcNow + CacheTtl);
            }

            return key;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "API key lookup failed; database-backed keys are temporarily unavailable.");
            return null;
        }
    }

    /// <summary>Forces a database lookup the next time a key is presented.</summary>
    public void Invalidate(string keyHash) => _cache.TryRemove(keyHash, out _);

    public void InvalidateAll() => _cache.Clear();

    private sealed record CacheEntry(GatewayPrincipal Principal, DateTimeOffset ExpiresAt);
}
