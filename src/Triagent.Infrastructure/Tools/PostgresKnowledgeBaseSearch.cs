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
        if (query.Length > KnowledgeBaseSearchLimits.MaxQueryLength)
            throw new ArgumentOutOfRangeException(nameof(query), $"Knowledge base queries must be {KnowledgeBaseSearchLimits.MaxQueryLength} characters or fewer.");
        if (topK is < 1 or > KnowledgeBaseSearchLimits.MaxTopK)
            throw new ArgumentOutOfRangeException(nameof(topK), $"Knowledge base search must return between 1 and {KnowledgeBaseSearchLimits.MaxTopK} articles.");

        var articles = await db.KbArticles.AsNoTracking()
            .Where(article => EF.Property<NpgsqlTsVector>(article, "SearchVector").Matches(EF.Functions.PlainToTsQuery("english", query)))
            .OrderByDescending(article => EF.Property<NpgsqlTsVector>(article, "SearchVector").Rank(EF.Functions.PlainToTsQuery("english", query)))
            .ThenBy(article => article.Title)
            .Take(topK)
            .Select(article => new { article.Id, article.Title, article.Body, article.Tags, article.UpdatedAt })
            .ToListAsync(cancellationToken);

        return articles
            .Select(article => new KnowledgeBaseHit(article.Id, article.Title, article.Body, article.Tags, article.UpdatedAt))
            .ToArray();
    }
}
