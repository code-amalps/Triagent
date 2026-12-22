using Triagent.Application.Llm;
using Triagent.Infrastructure.Persistence;

namespace Triagent.Infrastructure.Llm;

public sealed class LlmCallRecorder(TriagentDbContext db) : ILlmCallRecorder
{
    public async Task RecordAsync(LlmCallRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        db.LlmCalls.Add(new LlmCall
        {
            Id = record.Id,
            TenantId = record.TenantId,
            ExecutionId = record.ExecutionId,
            StepId = record.StepId,
            Purpose = record.Purpose,
            Provider = record.Provider,
            Model = record.Model,
            PromptVersion = record.PromptVersion,
            PromptTokens = record.PromptTokens,
            CompletionTokens = record.CompletionTokens,
            CostUsd = record.CostUsd,
            LatencyMs = record.LatencyMs,
            Status = record.Status,
            PromptRedactedHash = record.PromptRedactedHash,
            PromptText = record.PromptText,
            ResponseText = record.ResponseText,
            CreatedAt = record.CreatedAt
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
