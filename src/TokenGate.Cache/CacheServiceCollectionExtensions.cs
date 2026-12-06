using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;

namespace TokenGate.Cache;

/// <summary>Registers the exact cache with a Memory or Redis backend.</summary>
public static class CacheServiceCollectionExtensions
{
    public static IServiceCollection AddTokenGateCache(this IServiceCollection services)
    {
        services.AddSingleton(serviceProvider => new MemoryCacheStore(
            serviceProvider.GetRequiredService<IOptions<CacheOptions>>().Value));

        services.AddSingleton(serviceProvider => new RedisCacheStore(
            serviceProvider.GetRequiredService<IOptions<RedisOptions>>().Value,
            serviceProvider.GetRequiredService<IOptions<CacheOptions>>().Value,
            serviceProvider.GetRequiredService<ILogger<RedisCacheStore>>()));

        services.AddSingleton<CacheMetrics>();

        services.TryAddSingleton<ICacheStore>(serviceProvider =>
        {
            var cache = serviceProvider.GetRequiredService<IOptions<CacheOptions>>().Value;
            var redis = serviceProvider.GetRequiredService<IOptions<RedisOptions>>().Value;

            if (string.Equals(cache.Provider, "Redis", StringComparison.OrdinalIgnoreCase))
            {
                if (redis.Enabled && !string.IsNullOrWhiteSpace(redis.ConnectionString))
                {
                    return serviceProvider.GetRequiredService<RedisCacheStore>();
                }

                serviceProvider.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("TokenGate.Cache")
                    .LogWarning("Cache provider is Redis but Redis is disabled; using the in-memory cache.");
            }

            return serviceProvider.GetRequiredService<MemoryCacheStore>();
        });

        services.AddSingleton<IChatCache>(serviceProvider => new ChatCache(
            serviceProvider.GetRequiredService<ICacheStore>(),
            serviceProvider.GetRequiredService<IOptions<CacheOptions>>().Value,
            serviceProvider.GetRequiredService<CacheMetrics>(),
            serviceProvider.GetRequiredService<ILogger<ChatCache>>()));

        return services;
    }
}
