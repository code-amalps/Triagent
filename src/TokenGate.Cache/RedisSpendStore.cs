using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using TokenGate.Core;
using TokenGate.Core.Budgets;
using TokenGate.Core.Configuration;

namespace TokenGate.Cache;

/// <summary>
/// Redis-backed spend counters shared across gateway instances. Money is stored as scaled
/// integers (8 decimal places) so increments stay exact; the reservation script checks and
/// increments in one atomic step.
/// </summary>
public sealed class RedisSpendStore : ISpendStore
{
    private const decimal Scale = 100_000_000m;
    private static readonly TimeSpan ReconnectCooldown = TimeSpan.FromSeconds(5);

    private const string ReserveScript = """
        local current = tonumber(redis.call('GET', KEYS[1]) or '0')
        local amount = tonumber(ARGV[1])
        local limit = tonumber(ARGV[2])
        if current + amount > limit then
          return 0
        end
        redis.call('INCRBY', KEYS[1], amount)
        return 1
        """;

    private readonly RedisOptions _redis;
    private readonly BudgetOptions _budgets;
    private readonly ILogger<RedisSpendStore> _logger;
    private readonly object _gate = new();

    private IConnectionMultiplexer? _connection;
    private DateTimeOffset _nextConnectAttempt = DateTimeOffset.MinValue;

    public RedisSpendStore(
        RedisOptions redis,
        BudgetOptions budgets,
        ILogger<RedisSpendStore> logger)
    {
        _redis = redis;
        _budgets = budgets;
        _logger = logger;
    }

    public async Task<decimal> GetAsync(string key, CancellationToken cancellationToken)
    {
        var value = await GetDatabase().StringGetAsync(RedisKey(key)).ConfigureAwait(false);
        return value.IsNullOrEmpty ? 0m : Parse(value);
    }

    public async Task InitializeAsync(string key, decimal value, CancellationToken cancellationToken)
    {
        await GetDatabase()
            .StringSetAsync(RedisKey(key), ToScaled(value), when: When.NotExists)
            .ConfigureAwait(false);
    }

    public async Task<bool> TryReserveAsync(
        string key,
        decimal amount,
        decimal limit,
        CancellationToken cancellationToken)
    {
        var result = await GetDatabase()
            .ScriptEvaluateAsync(
                ReserveScript,
                [RedisKey(key)],
                [ToScaled(amount), ToScaledLimit(limit)])
            .ConfigureAwait(false);

        return (long)result == 1L;
    }

    public async Task CommitAsync(
        string key,
        decimal reserved,
        decimal actual,
        CancellationToken cancellationToken)
    {
        var delta = ToScaled(actual) - ToScaled(reserved);
        if (delta == 0)
        {
            return;
        }

        await GetDatabase().StringIncrementAsync(RedisKey(key), delta).ConfigureAwait(false);
    }

    private static RedisKey RedisKey(string key) => key;

    private static long ToScaled(decimal value) =>
        (long)decimal.Round(value * Scale, 0, MidpointRounding.AwayFromZero);

    /// <summary>Soft budgets use <see cref="decimal.MaxValue"/>; clamp it to a safe long.</summary>
    private static string ToScaledLimit(decimal value) =>
        (value >= 1_000_000_000_000m ? long.MaxValue : ToScaled(value))
        .ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static decimal Parse(RedisValue value) =>
        long.TryParse(value.ToString(), out var scaled) ? scaled / Scale : 0m;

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
                options.ConnectTimeout = Math.Clamp(_budgets.OperationTimeoutMs, 100, 5_000);
                options.SyncTimeout = options.ConnectTimeout;
                options.AsyncTimeout = options.ConnectTimeout;

                _connection = ConnectionMultiplexer.Connect(options);
                return _connection;
            }
            catch (Exception ex)
            {
                _nextConnectAttempt = now + ReconnectCooldown;
                _logger.LogWarning(ex, "Redis spend store connection failed; retrying after cooldown.");
                throw;
            }
        }
    }
}
