using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using TokenGate.Core;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Cache;

/// <summary>Raised when the Redis Stack search index is unavailable. The facade treats it as a miss.</summary>
public sealed class SemanticIndexUnavailableException : Exception
{
    public SemanticIndexUnavailableException(string message)
        : base(message)
    {
    }

    public SemanticIndexUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Redis Stack (RediSearch HNSW) semantic index. It is opt-in, tenant-scoped and fails open:
/// a missing module, a down server or a malformed index never blocks a user request.
/// </summary>
public sealed class RedisSemanticIndex : ISemanticIndex
{
    private static readonly TimeSpan ReconnectCooldown = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan UnavailableCooldown = TimeSpan.FromSeconds(30);

    private readonly RedisOptions _redis;
    private readonly CacheOptions _cache;
    private readonly ILogger<RedisSemanticIndex> _logger;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _indexGate = new(1, 1);

    private IConnectionMultiplexer? _connection;
    private DateTimeOffset _nextConnectAttempt = DateTimeOffset.MinValue;
    private DateTimeOffset _unavailableUntil = DateTimeOffset.MinValue;
    private bool _indexReady;

    public RedisSemanticIndex(RedisOptions redis, CacheOptions cache, ILogger<RedisSemanticIndex> logger)
    {
        _redis = redis;
        _cache = cache;
        _logger = logger;
    }

    public string Name => "RedisStack";

    public async Task AddAsync(SemanticIndexEntry entry, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var database = GetDatabase();
        await EnsureIndexAsync(database, entry.Vector.Length, cancellationToken).ConfigureAwait(false);

        var key = BuildKey(entry.Vector.Length, entry.TenantId, entry.Id);
        var values = new HashEntry[]
        {
            new("tenant", entry.TenantId),
            new("scope", entry.ScopeHash),
            new("numeric", entry.NumericSignature),
            new("vector", ToBytes(entry.Vector)),
            new("entry", JsonSerializer.Serialize(entry.Cache, JsonDefaults.Api)),
            new("created", entry.CreatedAt.ToString("O", CultureInfo.InvariantCulture))
        };

        try
        {
            await database.HashSetAsync(key, values).ConfigureAwait(false);
            await database.KeyExpireAsync(key, timeToLive <= TimeSpan.Zero ? TimeSpan.FromHours(1) : timeToLive)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            MarkUnavailable(ex);
            throw new SemanticIndexUnavailableException("Redis semantic index write failed.", ex);
        }
    }

    public async Task<SemanticMatch?> SearchAsync(
        string tenantId,
        string scopeHash,
        float[] vector,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentNullException.ThrowIfNull(vector);

        var database = GetDatabase();
        await EnsureIndexAsync(database, vector.Length, cancellationToken).ConfigureAwait(false);

        var index = IndexName(vector.Length);
        var query = $"(@tenant:{{{EscapeTag(tenantId)}}} @scope:{{{EscapeTag(scopeHash)}}})=>[KNN 1 @vector $vec AS score]";
        try
        {
            var result = await database.ExecuteAsync(
                "FT.SEARCH",
                index,
                query,
                "PARAMS", "2", "vec", ToBytes(vector),
                "SORTBY", "score",
                "LIMIT", "0", "1",
                "RETURN", "5", "entry", "score", "tenant", "scope", "numeric",
                "DIALECT", "2").ConfigureAwait(false);

            var rows = (RedisResult[]?)result;
            if (rows is null || rows.Length < 3 || (long)rows[0] == 0)
            {
                return null;
            }

            var fields = (RedisResult[]?)rows[2];
            if (fields is null)
            {
                return null;
            }

            string? payload = null;
            string? returnedTenant = null;
            string? returnedScope = null;
            string? numericSignature = null;
            double distance = 1d;
            for (var i = 0; i + 1 < fields.Length; i += 2)
            {
                var name = (string?)fields[i];
                switch (name)
                {
                    case "entry":
                        payload = (string?)fields[i + 1];
                        break;
                    case "score":
                        distance = (double)fields[i + 1];
                        break;
                    case "tenant":
                        returnedTenant = (string?)fields[i + 1];
                        break;
                    case "scope":
                        returnedScope = (string?)fields[i + 1];
                        break;
                    case "numeric":
                        numericSignature = (string?)fields[i + 1];
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(payload) ||
                !string.Equals(returnedTenant, tenantId, StringComparison.Ordinal) ||
                !string.Equals(returnedScope, scopeHash, StringComparison.Ordinal))
            {
                return null;
            }

            var cache = JsonSerializer.Deserialize<CacheEntry>(payload, JsonDefaults.Api);
            if (cache is null)
            {
                return null;
            }

            var similarity = Math.Clamp(1d - distance, 0d, 1d);
            var entry = new SemanticIndexEntry(
                string.Empty,
                tenantId,
                scopeHash,
                numericSignature ?? string.Empty,
                [],
                cache,
                DateTimeOffset.UtcNow);
            return new SemanticMatch(entry, similarity);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            MarkUnavailable(ex);
            throw new SemanticIndexUnavailableException("Redis semantic index search failed.", ex);
        }
    }

    public async Task<long> PurgeAsync(string? tenantId, CancellationToken cancellationToken)
    {
        var connection = GetConnection();
        var database = connection.GetDatabase();
        var pattern = string.IsNullOrWhiteSpace(tenantId)
            ? ProductInfo.SemanticKeyPrefix + "*"
            : $"{ProductInfo.SemanticKeyPrefix}*:{tenantId}:*";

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

    public async Task<SemanticIndexStats> GetStatsAsync(CancellationToken cancellationToken)
    {
        var connection = GetConnection();
        var database = connection.GetDatabase();
        var pattern = ProductInfo.SemanticKeyPrefix + "*";

        long entries = 0;
        long bytes = 0;
        const int sampleLimit = 1_000;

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

                bytes += (long)await database.ExecuteAsync("HSTRLEN", key, "entry").ConfigureAwait(false);
                bytes += (long)await database.ExecuteAsync("HSTRLEN", key, "vector").ConfigureAwait(false);
            }
        }

        return new SemanticIndexStats(Name, entries, bytes);
    }

    private async Task EnsureIndexAsync(IDatabase database, int dimensions, CancellationToken cancellationToken)
    {
        if (_indexReady)
        {
            return;
        }

        await _indexGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_indexReady)
            {
                return;
            }

            var index = IndexName(dimensions);
            try
            {
                await database.ExecuteAsync(
                    "FT.CREATE",
                    index,
                    "ON", "HASH",
                    "PREFIX", "1", IndexPrefix(dimensions),
                    "SCHEMA",
                    "tenant", "TAG",
                    "scope", "TAG",
                    "numeric", "TAG",
                    "vector", "VECTOR", "HNSW", "6",
                    "TYPE", "FLOAT32",
                    "DIM", dimensions,
                    "DISTANCE_METRIC", "COSINE").ConfigureAwait(false);
            }
            catch (RedisServerException ex) when (ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
            {
                // Expected after the first process creates the index.
            }

            _indexReady = true;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or RedisServerException)
        {
            MarkUnavailable(ex);
            throw new SemanticIndexUnavailableException(
                "Redis Stack search index is unavailable (is the RediSearch module installed?).",
                ex);
        }
        finally
        {
            _indexGate.Release();
        }
    }

    private IDatabase GetDatabase() => GetConnection().GetDatabase();

    private IConnectionMultiplexer GetConnection()
    {
        if (!_redis.Enabled || string.IsNullOrWhiteSpace(_redis.ConnectionString))
        {
            throw new SemanticIndexUnavailableException("Redis is disabled or has no connection string.");
        }

        var now = DateTimeOffset.UtcNow;
        if (now < _unavailableUntil)
        {
            throw new SemanticIndexUnavailableException("Redis semantic index is in unavailable cooldown.");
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

            if (now < _nextConnectAttempt)
            {
                throw new SemanticIndexUnavailableException("Redis is in reconnect cooldown.");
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
                MarkUnavailable(ex);
                throw new SemanticIndexUnavailableException("Redis semantic index connection failed.", ex);
            }
        }
    }

    private void MarkUnavailable(Exception exception)
    {
        _unavailableUntil = DateTimeOffset.UtcNow + UnavailableCooldown;
        _logger.LogWarning(exception, "Redis semantic index is unavailable; semantic lookups fail open for 30 seconds.");
    }

    private static string IndexPrefix(int dimensions) => $"{ProductInfo.SemanticKeyPrefix}{dimensions}:";

    private static string IndexName(int dimensions) => $"{ProductInfo.SemanticKeyPrefix}idx:{dimensions}";

    private static string BuildKey(int dimensions, string tenantId, string id) =>
        $"{IndexPrefix(dimensions)}{tenantId}:{id}";

    private static string EscapeTag(string value)
    {
        const string specials = " ,.<>{}[]\"':;!@#$%^&*()-+=~|\\/";
        var builder = new StringBuilder(value.Length + 8);
        foreach (var character in value)
        {
            if (specials.IndexOf(character) >= 0)
            {
                builder.Append('\\');
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private static byte[] ToBytes(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        return bytes;
    }
}
