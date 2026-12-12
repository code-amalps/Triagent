using System.Text.Json;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;
using TokenGate.Core.Tokens;

namespace TokenGate.Core.Caching;

/// <summary>Outcome of applying the configured trimming policies to one request.</summary>
public sealed record TrimResult(
    ChatRequest Request,
    int OriginalMessages,
    int TrimmedMessages,
    int RemovedMessages,
    int OriginalPromptTokens,
    int TrimmedPromptTokens,
    bool MaxTokensCapped,
    bool Changed)
{
    public int PromptTokensRemoved => Math.Max(0, OriginalPromptTokens - TrimmedPromptTokens);
}

/// <summary>Process-lifetime counters for trimming policies. Used by the admin cache page.</summary>
public sealed class TrimmingMetrics
{
    private long _calls;
    private long _changed;
    private long _messagesRemoved;
    private long _promptTokensRemoved;
    private long _historyTrims;
    private long _deduped;
    private long _stabilized;
    private long _maxTokensCapped;

    public void Record(TrimResult result)
    {
        Interlocked.Increment(ref _calls);
        if (result.Changed)
        {
            Interlocked.Increment(ref _changed);
        }

        if (result.RemovedMessages > 0)
        {
            Interlocked.Add(ref _messagesRemoved, result.RemovedMessages);
        }

        if (result.PromptTokensRemoved > 0)
        {
            Interlocked.Add(ref _promptTokensRemoved, result.PromptTokensRemoved);
        }
    }

    public void RecordPolicy(bool historyTrimmed, bool deduped, bool stabilized, bool maxTokensCapped)
    {
        if (historyTrimmed)
        {
            Interlocked.Increment(ref _historyTrims);
        }

        if (deduped)
        {
            Interlocked.Increment(ref _deduped);
        }

        if (stabilized)
        {
            Interlocked.Increment(ref _stabilized);
        }

        if (maxTokensCapped)
        {
            Interlocked.Increment(ref _maxTokensCapped);
        }
    }

    public TrimmingStats Snapshot() => new(
        Interlocked.Read(ref _calls),
        Interlocked.Read(ref _changed),
        Interlocked.Read(ref _messagesRemoved),
        Interlocked.Read(ref _promptTokensRemoved),
        Interlocked.Read(ref _historyTrims),
        Interlocked.Read(ref _deduped),
        Interlocked.Read(ref _stabilized),
        Interlocked.Read(ref _maxTokensCapped));
}

/// <summary>Immutable snapshot of trimming counters.</summary>
public readonly record struct TrimmingStats(
    long Calls,
    long Changed,
    long MessagesRemoved,
    long PromptTokensRemoved,
    long HistoryTrims,
    long Deduped,
    long Stabilized,
    long MaxTokensCapped);

/// <summary>
/// Applies the configured prompt-trimming policies in a deterministic order:
/// system-prompt stabilization, duplicate removal, history window, then the max-token cap.
/// Each policy has an independent toggle and the original request is never mutated.
/// </summary>
public sealed class PromptTrimmer
{
    private readonly TrimmingOptions _options;
    private readonly TrimmingMetrics _metrics;
    private readonly double _tokensPerWord;

    public PromptTrimmer(TrimmingOptions options, TrimmingMetrics metrics, double tokensPerWord)
    {
        _options = options;
        _metrics = metrics;
        _tokensPerWord = tokensPerWord;
    }

    public TrimResult Trim(ChatRequest request, string? deployment)
    {
        ArgumentNullException.ThrowIfNull(request);

        var originalPromptTokens = TokenEstimator.EstimatePrompt(request, _tokensPerWord);
        if (!_options.Enabled)
        {
            var unchanged = new TrimResult(
                request,
                request.Messages.Count,
                request.Messages.Count,
                0,
                originalPromptTokens,
                originalPromptTokens,
                false,
                false);
            _metrics.Record(unchanged);
            return unchanged;
        }

        var trimmed = Clone(request);
        var originalMessages = trimmed.Messages.Count;
        var stabilized = false;
        var deduped = false;
        var historyTrimmed = false;
        var maxTokensCapped = false;
        var supportsToolFlow = trimmed.HasTools;

        if (_options.StabilizeSystemPromptEnabled)
        {
            stabilized = StabilizeSystemPrompt(trimmed);
        }

        if (_options.DedupeContextEnabled && !supportsToolFlow)
        {
            deduped = DedupeMessages(trimmed);
        }

        if (_options.HistoryWindowEnabled && !supportsToolFlow)
        {
            historyTrimmed = ApplyHistoryWindow(trimmed);
        }

        if (_options.MaxTokensCapEnabled)
        {
            maxTokensCapped = ApplyMaxTokensCap(trimmed, deployment);
        }

        var trimmedPromptTokens = TokenEstimator.EstimatePrompt(trimmed, _tokensPerWord);
        var removedMessages = Math.Max(0, originalMessages - trimmed.Messages.Count);
        var changed = removedMessages > 0 ||
                      maxTokensCapped ||
                      stabilized ||
                      deduped ||
                      historyTrimmed;

        var result = new TrimResult(
            trimmed,
            originalMessages,
            trimmed.Messages.Count,
            removedMessages,
            originalPromptTokens,
            trimmedPromptTokens,
            maxTokensCapped,
            changed);

        _metrics.Record(result);
        _metrics.RecordPolicy(historyTrimmed, deduped, stabilized, maxTokensCapped);
        return result;
    }

    private static bool StabilizeSystemPrompt(ChatRequest request)
    {
        var system = request.Messages.Where(message => IsSystemRole(message.Role)).ToList();
        if (system.Count == 0)
        {
            return false;
        }

        var changed = false;
        foreach (var message in system)
        {
            if (message.Content is { ValueKind: JsonValueKind.String } content)
            {
                var text = content.GetString() ?? string.Empty;
                var normalized = CacheKeyBuilder.NormalizeText(text);
                if (!string.Equals(text, normalized, StringComparison.Ordinal))
                {
                    message.Content = JsonSerializer.SerializeToElement(normalized, JsonDefaults.Api);
                    changed = true;
                }
            }
        }

        var nonSystem = request.Messages.Where(message => !IsSystemRole(message.Role)).ToList();
        if (system.Count > 0 && nonSystem.Count > 0)
        {
            var systemBeforeNonSystem = request.Messages
                .TakeWhile(message => IsSystemRole(message.Role))
                .Count() == system.Count;
            if (!systemBeforeNonSystem)
            {
                request.Messages = [.. system, .. nonSystem];
                changed = true;
            }
        }

        return changed;
    }

    private static bool DedupeMessages(ChatRequest request)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unique = new List<ChatMessage>(request.Messages.Count);
        var removed = false;

        foreach (var message in request.Messages)
        {
            if (IsSystemRole(message.Role))
            {
                unique.Add(message);
                continue;
            }

            var text = CacheKeyBuilder.NormalizeText(message.GetText());
            var key = (message.Role ?? string.Empty).Trim().ToLowerInvariant() + '\u001f' + text;
            if (text.Length > 0 && !seen.Add(key))
            {
                removed = true;
                continue;
            }

            unique.Add(message);
        }

        if (removed)
        {
            request.Messages = unique;
        }

        return removed;
    }

    private bool ApplyHistoryWindow(ChatRequest request)
    {
        var keep = Math.Max(1, _options.HistoryWindowMessages);
        var system = request.Messages.Where(message => IsSystemRole(message.Role)).ToList();
        var nonSystem = request.Messages.Where(message => !IsSystemRole(message.Role)).ToList();
        if (nonSystem.Count <= keep)
        {
            return false;
        }

        request.Messages = [.. system, .. nonSystem.Skip(nonSystem.Count - keep)];
        return true;
    }

    /// <summary>Applies the configured max-token cap for a deployment. Exposed for re-routing.</summary>
    public bool ApplyMaxTokensCap(ChatRequest request, string? deployment)
    {
        if (!_options.Enabled || !_options.MaxTokensCapEnabled)
        {
            return false;
        }

        return ApplyMaxTokensCapCore(request, deployment);
    }

    private bool ApplyMaxTokensCapCore(ChatRequest request, string? deployment)
    {
        var cap = _options.GetMaxTokens(deployment);
        if (cap <= 0)
        {
            return false;
        }

        var capped = false;
        if (request.MaxTokens is { } maxTokens)
        {
            if (maxTokens > cap)
            {
                request.MaxTokens = cap;
                capped = true;
            }
        }
        else if (request.MaxCompletionTokens is { } maxCompletionTokens)
        {
            if (maxCompletionTokens > cap)
            {
                request.MaxCompletionTokens = cap;
                capped = true;
            }
        }
        else
        {
            request.MaxTokens = cap;
            capped = true;
        }

        return capped;
    }

    private static bool IsSystemRole(string? role) =>
        string.Equals(role, "system", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, "developer", StringComparison.OrdinalIgnoreCase);

    private static ChatRequest Clone(ChatRequest request) => new()
    {
        Model = request.Model,
        Messages = request.Messages.Select(CloneMessage).ToList(),
        Temperature = request.Temperature,
        TopP = request.TopP,
        MaxTokens = request.MaxTokens,
        MaxCompletionTokens = request.MaxCompletionTokens,
        Stream = request.Stream,
        StreamOptions = request.StreamOptions is null
            ? null
            : new StreamOptions { IncludeUsage = request.StreamOptions.IncludeUsage },
        Tools = request.Tools is null ? null : [.. request.Tools],
        ToolChoice = request.ToolChoice,
        ResponseFormat = request.ResponseFormat,
        Seed = request.Seed,
        Stop = request.Stop,
        N = request.N,
        Logprobs = request.Logprobs,
        TopLogprobs = request.TopLogprobs,
        User = request.User,
        Extra = request.Extra is null ? null : new Dictionary<string, JsonElement>(request.Extra)
    };

    private static ChatMessage CloneMessage(ChatMessage message) => new()
    {
        Role = message.Role,
        Content = message.Content,
        Name = message.Name,
        ToolCalls = message.ToolCalls is null ? null : [.. message.ToolCalls],
        ToolCallId = message.ToolCallId,
        Extra = message.Extra is null ? null : new Dictionary<string, JsonElement>(message.Extra)
    };
}
