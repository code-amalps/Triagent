using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Tools;

public sealed class PostgresKnowledgeBaseSearch(TriagentDbContext db) : IKnowledgeBaseSearch
{
    public async Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (query.Length > 300) throw new ArgumentOutOfRangeException(nameof(query), "Knowledge base queries must be 300 characters or fewer.");
        if (topK is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(topK), "Knowledge base tool lookup must return between 1 and 5 articles.");

        var articles = await db.KbArticles.AsNoTracking()
            .Where(article => EF.Property<NpgsqlTsVector>(article, "SearchVector").Matches(EF.Functions.PlainToTsQuery("english", query)))
            .OrderByDescending(article => EF.Property<NpgsqlTsVector>(article, "SearchVector").Rank(EF.Functions.PlainToTsQuery("english", query)))
            .Take(topK)
            .Select(article => new { article.Id, article.Title, article.Body, article.Tags })
            .ToListAsync(cancellationToken);

        return articles.Select(article => new KnowledgeBaseHit(article.Id, article.Title, article.Body, article.Tags)).ToArray();
    }
}
