using Microsoft.EntityFrameworkCore;

namespace Triagent.Api.Pagination;

public static class PaginationExtensions
{
    public static async Task<PageResult<T>> PaginateAsync<T>(this IQueryable<T> query, PageRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Page < 1 || request.PageSize is < 1 or > 100 || request.Page > int.MaxValue / request.PageSize)
            throw new ArgumentOutOfRangeException(nameof(request), "Validate the page request before querying.");

        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToListAsync(cancellationToken);
        return new PageResult<T>(items, total, request.Page, request.PageSize);
    }
}
