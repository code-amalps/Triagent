using Triagent.Application.Tools;

namespace Triagent.UnitTests;

internal sealed class NoOpKnowledgeBaseSearch : IKnowledgeBaseSearch
{
    public Task<IReadOnlyList<KnowledgeBaseHit>> SearchAsync(string query, int topK, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<KnowledgeBaseHit>>([]);
}
