using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Triagent.Application.Llm;

namespace Triagent.Infrastructure.Llm;

public static class LlmPromptRedactor
{
    private static readonly Regex EmailPattern = new(
        @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PhonePattern = new(
        @"(?<![\w-])(?:\+\d{1,3}[\s.-]?)?(?:\(\d{2,4}\)[\s.-]?)?\d{3,5}[\s.-]\d{3,4}(?:[\s.-]\d{3,4})?(?![\w-])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string Redact(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var withoutEmails = EmailPattern.Replace(value, "<email>");
        return PhonePattern.Replace(withoutEmails, "<phone>");
    }

    public static string BuildRedactedPrompt(string systemPrompt, IEnumerable<LlmMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var canonical = new
        {
            system = systemPrompt ?? string.Empty,
            messages = messages.Select(message => new { role = message.Role, content = message.Content }).ToArray()
        };
        return Redact(JsonSerializer.Serialize(canonical));
    }

    public static string Hash(string redactedPrompt)
    {
        ArgumentNullException.ThrowIfNull(redactedPrompt);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(redactedPrompt))).ToLowerInvariant();
    }
}
