using System.Text;
using TokenGate.Core.Models;

namespace TokenGate.Core.Tokens;

/// <summary>Cheap deterministic token estimates used when a provider omits usage.</summary>
public static class TokenEstimator
{
    /// <summary>Default approximation: one token per 0.75 words.</summary>
    public const double DefaultTokensPerWord = 1.3;

    /// <summary>Estimates the token count of a string.</summary>
    public static int Estimate(string? text, double tokensPerWord = DefaultTokensPerWord)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return Math.Max(1, (int)Math.Ceiling(words * tokensPerWord));
    }

    /// <summary>Estimates prompt tokens across messages, roles and tool definitions.</summary>
    public static int EstimatePrompt(ChatRequest request, double tokensPerWord = DefaultTokensPerWord)
    {
        var builder = new StringBuilder();
        foreach (var message in request.Messages)
        {
            builder.Append(message.Role).Append(' ').Append(message.GetText()).Append(' ');
        }

        if (request.Tools is { Count: > 0 })
        {
            foreach (var tool in request.Tools)
            {
                builder.Append(tool.GetRawText()).Append(' ');
            }
        }

        return Estimate(builder.ToString(), tokensPerWord);
    }
}
