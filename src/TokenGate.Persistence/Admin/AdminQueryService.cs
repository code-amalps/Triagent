using Microsoft.EntityFrameworkCore;
using TokenGate.Core.Metering;

namespace TokenGate.Persistence.Admin;

/// <summary>Totals returned by the admin usage summary endpoint.</summary>
public sealed record UsageSummary(
    long Requests,
    long PromptTokens,
    long CompletionTokens,
    decimal CostUsd,
    long CacheHits,
    double CacheHitRatio,
    long TokensSaved,
    decimal CostAvoidedUsd,
    long InternalRequests,
    decimal InternalCostUsd);

/// <summary>One bucket in a usage time series.</summary>
public sealed record UsageTimeSeriesPoint(
    DateTimeOffset BucketStart,
    long Requests,
    long PromptTokens,
    long CompletionTokens,
    decimal CostUsd,
    long CacheHits);

/// <summary>One grouped row in a usage breakdown.</summary>
public sealed record UsageBreakdownRow(
    string Key,
    long Requests,
    long PromptTokens,
    long CompletionTokens,
    decimal CostUsd);

/// <summary>Filters shared by the admin usage and request explorer endpoints.</summary>
public sealed record UsageFilter(
    DateTimeOffset From,
    DateTimeOffset To,
    string? TenantId = null,
    string? App = null,
    string? Feature = null,
    string? Model = null,
    int? StatusCode = null,
    string? CacheStatus = null,
    bool? Streamed = null);

/// <summary>Read-side queries for the admin API.</summary>
public sealed class AdminQueryService
{
    private readonly TokenGateDbContext _db;

    public AdminQueryService(TokenGateDbContext db)
    {
        _db = db;
    }

    public async Task<UsageSummary> GetSummaryAsync(UsageFilter filter, CancellationToken cancellationToken)
    {
        var query = Apply(_db.Requests.AsNoTracking(), filter);
        var requests = await query.LongCountAsync(cancellationToken);
        var promptTokens = await query.SumAsync(x => (long)x.PromptTokens, cancellationToken);
        var completionTokens = await query.SumAsync(x => (long)x.CompletionTokens, cancellationToken);
        var cost = await query.SumAsync(x => x.CostUsd, cancellationToken);
        var cacheHits = await query.LongCountAsync(
            x => x.CacheStatus == CacheStatuses.HitExact || x.CacheStatus == CacheStatuses.HitSemantic,
            cancellationToken);
        var tokensSaved = await query.Where(x => !x.Internal)
            .SumAsync(x => (long)x.TokensSaved, cancellationToken);
        var costAvoided = await query.Where(x => !x.Internal)
            .SumAsync(x => x.CostAvoidedUsd, cancellationToken);
        var internalRequests = await query.LongCountAsync(x => x.Internal, cancellationToken);
        var internalCost = await query.Where(x => x.Internal)
            .SumAsync(x => x.CostUsd, cancellationToken);

        return new UsageSummary(
            requests,
            promptTokens,
            completionTokens,
            cost,
            cacheHits,
            requests == 0 ? 0 : (double)cacheHits / requests,
            tokensSaved,
            costAvoided,
            internalRequests,
            internalCost);
    }

    public async Task<IReadOnlyList<UsageTimeSeriesPoint>> GetTimeSeriesAsync(
        UsageFilter filter,
        string bucket,
        CancellationToken cancellationToken)
    {
        var query = Apply(_db.Requests.AsNoTracking(), filter);
        var rows = await query
            .Select(x => new { x.CreatedAt, x.PromptTokens, x.CompletionTokens, x.CostUsd, x.CacheStatus })
            .ToListAsync(cancellationToken);

        var useDay = string.Equals(bucket, "day", StringComparison.OrdinalIgnoreCase);
        return rows
            .GroupBy(x => Truncate(x.CreatedAt, useDay))
            .OrderBy(x => x.Key)
            .Select(group => new UsageTimeSeriesPoint(
                group.Key,
                group.LongCount(),
                group.Sum(x => (long)x.PromptTokens),
                group.Sum(x => (long)x.CompletionTokens),
                group.Sum(x => x.CostUsd),
                group.LongCount(x => x.CacheStatus is CacheStatuses.HitExact or CacheStatuses.HitSemantic)))
            .ToList();
    }

    public async Task<IReadOnlyList<UsageBreakdownRow>> GetBreakdownAsync(
        UsageFilter filter,
        string by,
        CancellationToken cancellationToken)
    {
        var query = Apply(_db.Requests.AsNoTracking(), filter);

        return by.ToLowerInvariant() switch
        {
            "app" => await GroupAsync(query, x => x.App),
            "feature" => await GroupAsync(query, x => x.Feature),
            "model" => await GroupAsync(query, x => x.ServedDeployment),
            "team" => await GroupAsync(query, x => x.TeamId),
            "tenant" => await GroupAsync(query, x => x.TenantId),
            _ => throw new ArgumentException($"Unknown breakdown dimension '{by}'.", nameof(by))
        };
    }

    public async Task<IReadOnlyList<RequestRecord>> GetRequestsAsync(
        UsageFilter filter,
        string? cursor,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = Apply(_db.Requests.AsNoTracking(), filter);
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            query = query.Where(x => string.Compare(x.Id, cursor) < 0);
        }

        return await query
            .OrderByDescending(x => x.Id)
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<RequestRecord>> GetRequestsForExportAsync(
        UsageFilter filter,
        int limit,
        CancellationToken cancellationToken) =>
        await Apply(_db.Requests.AsNoTracking(), filter)
            .OrderByDescending(x => x.Id)
            .Take(Math.Clamp(limit, 1, 10_000))
            .ToListAsync(cancellationToken);

    public Task<RequestRecord?> GetRequestAsync(string id, CancellationToken cancellationToken) =>
        _db.Requests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    private static IQueryable<RequestRecord> Apply(IQueryable<RequestRecord> query, UsageFilter filter)
    {
        query = query.Where(x => x.CreatedAt >= filter.From && x.CreatedAt <= filter.To);

        if (!string.IsNullOrWhiteSpace(filter.TenantId))
        {
            query = query.Where(x => x.TenantId == filter.TenantId);
        }

        if (!string.IsNullOrWhiteSpace(filter.App))
        {
            query = query.Where(x => x.App == filter.App);
        }

        if (!string.IsNullOrWhiteSpace(filter.Feature))
        {
            query = query.Where(x => x.Feature == filter.Feature);
        }

        if (!string.IsNullOrWhiteSpace(filter.Model))
        {
            query = query.Where(x => x.ServedDeployment == filter.Model);
        }

        if (filter.StatusCode is not null)
        {
            query = query.Where(x => x.StatusCode == filter.StatusCode);
        }

        if (!string.IsNullOrWhiteSpace(filter.CacheStatus))
        {
            query = query.Where(x => x.CacheStatus == filter.CacheStatus);
        }

        if (filter.Streamed is not null)
        {
            query = query.Where(x => x.Streamed == filter.Streamed);
        }

        return query;
    }

    private static async Task<IReadOnlyList<UsageBreakdownRow>> GroupAsync(
        IQueryable<RequestRecord> query,
        System.Linq.Expressions.Expression<Func<RequestRecord, string?>> selector)
    {
        var rows = await query
            .GroupBy(selector)
            .Select(group => new
            {
                Key = group.Key,
                Requests = group.LongCount(),
                PromptTokens = group.Sum(x => (long)x.PromptTokens),
                CompletionTokens = group.Sum(x => (long)x.CompletionTokens),
                CostUsd = group.Sum(x => x.CostUsd)
            })
            .ToListAsync();

        return rows
            .Select(x => new UsageBreakdownRow(
                string.IsNullOrWhiteSpace(x.Key) ? "(none)" : x.Key!,
                x.Requests,
                x.PromptTokens,
                x.CompletionTokens,
                x.CostUsd))
            .OrderByDescending(x => x.CostUsd)
            .ToList();
    }

    private static DateTimeOffset Truncate(DateTimeOffset value, bool byDay)
    {
        var utc = value.ToUniversalTime();
        return byDay
            ? new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero)
            : new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
    }
}
