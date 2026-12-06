using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TokenGate.Core.Pricing;
using TokenGate.Persistence.Entities;

namespace TokenGate.Persistence.Pricing;

/// <summary>
/// Reads effective-dated prices from the database and caches them briefly. Database
/// failures return the last known prices (or <c>null</c>) so chat requests keep flowing.
/// </summary>
public sealed class EfPricingCatalog : IPricingCatalog
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EfPricingCatalog> _logger;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private long _nextFailureLogTicks;

    public EfPricingCatalog(IServiceScopeFactory scopeFactory, ILogger<EfPricingCatalog> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task<PriceQuote?> GetPriceAsync(string deployment, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var rows = await GetRowsAsync(deployment, cancellationToken);
        if (rows is null || rows.Count == 0)
        {
            return null;
        }

        PriceEntity? match = null;
        foreach (var row in rows)
        {
            if (row.EffectiveFrom <= at && (match is null || row.EffectiveFrom > match.EffectiveFrom))
            {
                match = row;
            }
        }

        return match is null
            ? null
            : new PriceQuote(match.InPer1MUsd, match.OutPer1MUsd, match.CachedInPer1MUsd, match.EffectiveFrom);
    }

    public void Invalidate() => _cache.Clear();

    private async Task<IReadOnlyList<PriceEntity>?> GetRowsAsync(string deployment, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(deployment, out var cached) &&
            DateTimeOffset.UtcNow - cached.LoadedAt < CacheTtl)
        {
            return cached.Rows;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<TokenGateDbContext>();
            var rows = await db.Prices
                .AsNoTracking()
                .Where(x => x.Deployment == deployment)
                .ToListAsync(cancellationToken);

            _cache[deployment] = new CacheEntry(rows, DateTimeOffset.UtcNow);
            return rows;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailureThrottled(ex);
            return cached?.Rows;
        }
    }

    private void LogFailureThrottled(Exception ex)
    {
        var now = DateTimeOffset.UtcNow.UtcTicks;
        var previous = Interlocked.Read(ref _nextFailureLogTicks);
        if (now < previous)
        {
            return;
        }

        Interlocked.Exchange(ref _nextFailureLogTicks, now + TimeSpan.FromSeconds(30).Ticks);
        _logger.LogWarning(ex, "Price lookup failed; falling back to configured prices.");
    }

    private sealed record CacheEntry(IReadOnlyList<PriceEntity> Rows, DateTimeOffset LoadedAt);
}
