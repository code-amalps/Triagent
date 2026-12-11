using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TokenGate.Core.Configuration;
using TokenGate.Core.Models;

namespace TokenGate.Core.Caching;

/// <summary>
/// Semantic-cache eligibility and scope rules. The exact cache remains the first line of
/// defence; the semantic cache only sees requests that are already exact-cache eligible and
/// whose conversation is short enough to make reuse safe.
/// </summary>
public static class SemanticEligibility
{
    public static bool IsEligible(CacheOptions options, ChatRequest request, string? cacheDirective)
    {
        if (!options.Enabled || !options.SemanticEnabled || !CacheEligibility.IsEligible(options, request, cacheDirective))
        {
            return false;
        }

        if (request.Messages.Count == 0 || string.IsNullOrWhiteSpace(request.GetLastUserText()))
        {
            return false;
        }

        if (options.SemanticExcludeTools && request.HasTools)
        {
            return false;
        }

        if (options.SemanticExcludeResponseFormat &&
            request.ResponseFormat is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined })
        {
            return false;
        }

        var turns = request.Messages.Count(message => !IsSystemRole(message.Role));
        return turns <= Math.Max(1, options.SemanticMaxTurns);
    }

    /// <summary>
    /// Builds a stable hash of the resolved deployment, every earlier message (including system,
    /// developer, user and assistant history), the tool set, tool choice and response format.
    /// Only the last user turn may vary for a semantic hit; history is part of the scope so a
    /// follow-up question cannot match a different conversation.
    /// </summary>
    public static string BuildScope(ChatRequest request, string? deployment = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var lastUserIndex = LastUserIndex(request.Messages);
        var builder = new StringBuilder();
        builder.Append("deployment\u001f")
            .Append((deployment ?? string.Empty).Trim().ToLowerInvariant())
            .Append('\u001d');
        for (var index = 0; index < request.Messages.Count; index++)
        {
            if (index == lastUserIndex)
            {
                continue;
            }

            var message = request.Messages[index];
            builder.Append("message\u001f")
                .Append((message.Role ?? string.Empty).Trim().ToLowerInvariant())
                .Append('\u001e')
                .Append((message.Name ?? string.Empty).Trim())
                .Append('\u001e')
                .Append(CacheKeyBuilder.NormalizeText(message.GetText()))
                .Append('\u001d');
        }

        builder.Append("tools\u001f");
        if (request.Tools is { Count: > 0 })
        {
            foreach (var tool in request.Tools
                         .Select(tool => tool.GetRawText())
                         .OrderBy(text => text, StringComparer.Ordinal))
            {
                builder.Append(tool).Append('\u001e');
            }
        }

        builder.Append('\u001d').Append("tool_choice\u001f");
        AppendElement(builder, request.ToolChoice);

        builder.Append('\u001d').Append("response_format\u001f");
        AppendElement(builder, request.ResponseFormat);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool IsSystemRole(string? role) =>
        string.Equals(role, "system", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, "developer", StringComparison.OrdinalIgnoreCase);

    private static int LastUserIndex(IReadOnlyList<ChatMessage> messages)
    {
        for (var index = messages.Count - 1; index >= 0; index--)
        {
            if (string.Equals(messages[index].Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private static void AppendElement(StringBuilder builder, JsonElement? element)
    {
        if (element is not { } value || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            builder.Append("null");
            return;
        }

        builder.Append(value.GetRawText());
    }
}

/// <summary>
/// Guardrails for a candidate semantic match. Numbers and identifier-like tokens are a common
/// source of confidently wrong reuse, so a candidate with a different numeric signature is
/// rejected even when the embedding similarity is high.
/// </summary>
public static class SemanticGuard
{
    private static readonly char[] TokenSeparators =
        [' ', '\t', '\r', '\n', ',', ';', ':', '(', ')', '[', ']', '{', '}', '<', '>', '"', '\'', '|'];

    /// <summary>
    /// Returns a stable, privacy-preserving signature of every numeric and identifier token in
    /// the text. An empty string means the text contains no such tokens.
    /// </summary>
    public static string ExtractNumericSignature(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var tokens = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var raw in text.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Trim('.', '!', '?', '\\', '/', '-', '_');
            if (token.Length == 0)
            {
                continue;
            }

            if (token.Any(char.IsDigit))
            {
                tokens.Add(token);
            }
        }

        if (tokens.Count == 0)
        {
            return string.Empty;
        }

        var joined = string.Join('\u001f', tokens.Select(token => token.ToLowerInvariant()));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(joined));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>True when the two signatures differ and at least one contains numeric tokens.</summary>
    public static bool Conflicts(string? querySignature, string? candidateSignature) =>
        !string.Equals(querySignature ?? string.Empty, candidateSignature ?? string.Empty, StringComparison.Ordinal) &&
        (!string.IsNullOrEmpty(querySignature) || !string.IsNullOrEmpty(candidateSignature));

    /// <summary>Formats a similarity for headers and logs using invariant culture.</summary>
    public static string FormatSimilarity(double similarity) =>
        Math.Clamp(similarity, 0d, 1d).ToString("0.0000", CultureInfo.InvariantCulture);
}
