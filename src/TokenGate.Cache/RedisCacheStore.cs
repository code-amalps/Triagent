using System.Text.Json;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using TokenGate.Core;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache;

/// <summary>
/// Redis-backed exact cache. Connections are created lazily and every failure is surfaced
/// to <see cref="ChatCache"/>, which turns it into a fail-open miss.
/// </summary>
public sealed class RedisCacheStore : ICacheStore
{
    private static readonly TimeSpan ReconnectCooldown = TimeSpan.FromSeconds(5);

    private readonly RedisOptions _redis;
    private readonly CacheOptions _cache;
    private readonly ILogger<RedisCacheStore> _logger;
    private readonly object _gate = new();

    private IConnectionMultiplexer? _connection;
    private DateTimeOffset _nextConnectAttempt = DateTimeOffset.MinValue;

    public RedisCacheStore(
        RedisOptions redis,
        CacheOptions cache,
        ILogger<RedisCacheStore> logger)
    {
        _redis = redis;
        _cache = cache;
        _logger = logger;
    }

    public string Name => "Redis";

    public async Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken)
    {
        var database = GetDatabase();
        var value = await database.StringGetAsync(key).ConfigureAwait(false);
        if (value.IsNullOrEmpty)
        {
            return null;
        }

        return JsonSerializer.Deserialize<CacheEntry>(value.ToString(), JsonDefaults.Api);
    }

    public async Task<bool> SetAsync(string key, CacheEntry entry, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        var database = GetDatabase();
        var payload = JsonSerializer.Serialize(entry, JsonDefaults.Api);
        return await database.StringSetAsync(key, payload, timeToLive).ConfigureAwait(false);
    }

    public async Task<long> PurgeAsync(string? keyPrefix, CancellationToken cancellationToken)
    {
        var connection = GetConnection();
        var database = connection.GetDatabase();
        var pattern = string.IsNullOrEmpty(keyPrefix)
            ? ProductInfo.CacheKeyPrefix + "*"
            : keyPrefix + "*";

        long removed = 0;
        var batch = new List<RedisKey>(250);

        foreach (var endpoint in connection.GetEndPoints())
        {
            var server = connection.GetServer(endpoint);
            if (!server.IsConnected)
            {
                continue;
            }

            await foreach (var key in server.KeysAsync(pattern: pattern, pageSize: 250).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                batch.Add(key);
                if (batch.Count < 250)
                {
                    continue;
                }

                removed += await database.KeyDeleteAsync(batch.ToArray()).ConfigureAwait(false);
                batch.Clear();
            }
        }

        if (batch.Count > 0)
        {
            removed += await database.KeyDeleteAsync(batch.ToArray()).ConfigureAwait(false);
        }

        return removed;
    }

    public async Task<CacheStoreStats> GetStatsAsync(CancellationToken cancellationToken)
    {
        var connection = GetConnection();
        var database = connection.GetDatabase();
        var pattern = ProductInfo.CacheKeyPrefix + "*";

        long entries = 0;
        long bytes = 0;
        const int sampleLimit = 5_000;

        foreach (var endpoint in connection.GetEndPoints())
        {
            var server = connection.GetServer(endpoint);
            if (!server.IsConnected)
            {
                continue;
            }

            await foreach (var key in server.KeysAsync(pattern: pattern, pageSize: 250).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries++;
                if (entries > sampleLimit)
                {
                    continue;
                }

                bytes += await database.StringLengthAsync(key).ConfigureAwait(false);
            }
        }

        return new CacheStoreStats(entries, bytes);
    }

    private IDatabase GetDatabase() => GetConnection().GetDatabase();

    private IConnectionMultiplexer GetConnection()
    {
        if (!_redis.Enabled || string.IsNullOrWhiteSpace(_redis.ConnectionString))
        {
            throw new InvalidOperationException("Redis is disabled or has no connection string.");
        }

        if (_connection is not null)
        {
            return _connection;
        }

        lock (_gate)
        {
            if (_connection is not null)
            {
                return _connection;
            }

            var now = DateTimeOffset.UtcNow;
            if (now < _nextConnectAttempt)
            {
                throw new InvalidOperationException("Redis is in reconnect cooldown.");
            }

            try
            {
                var options = ConfigurationOptions.Parse(_redis.ConnectionString);
                options.AbortOnConnectFail = false;
                options.ConnectRetry = 1;
                options.ConnectTimeout = Math.Clamp(_cache.OperationTimeoutMs, 100, 5_000);
                options.SyncTimeout = options.ConnectTimeout;
                options.AsyncTimeout = options.ConnectTimeout;

                _connection = ConnectionMultiplexer.Connect(options);
                return _connection;
            }
            catch (Exception ex)
            {
                _nextConnectAttempt = now + ReconnectCooldown;
                _logger.LogWarning(ex, "Redis cache connection failed; retrying after cooldown.");
                throw;
            }
        }
    }
}
