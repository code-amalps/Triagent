using System.Text;
using System.Text.RegularExpressions;

namespace TokenGate.Evaluation.Redaction;

/// <summary>
/// Best-effort PII and secret redaction. Detectors use conservative patterns and checksum
/// validation where possible so dates, order ids and other numeric identifiers are not
/// mistaken for payment cards or IBANs. Redaction is not a guarantee: document the gaps.
/// </summary>
public sealed class RegexRedactor : IRedactor
{
    private const RegexOptions Options =
        RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex ApiKeyPattern = new(
        @"\b(?:tg_(?:live|test|admin)_[A-Za-z0-9_-]{8,}|sk-[A-Za-z0-9_-]{16,}|AKIA[0-9A-Z]{16}|ghp_[A-Za-z0-9]{20,}|xox[baprs]-[A-Za-z0-9-]{10,}|AIza[0-9A-Za-z_-]{30,})\b",
        Options);

    private static readonly Regex JwtPattern = new(
        @"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b",
        Options);

    private static readonly Regex EmailPattern = new(
        @"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b",
        Options);

    private static readonly Regex CardCandidatePattern = new(
        @"(?<![\dA-Za-z])(?:\d[ -]?){12,18}\d(?![\dA-Za-z])",
        Options);

    private static readonly Regex IbanCandidatePattern = new(
        @"(?<![A-Z0-9])[A-Z]{2}\d{2}[A-Z0-9]{11,30}(?![A-Z0-9])",
        Options | RegexOptions.IgnoreCase);

    private static readonly Regex E164PhonePattern = new(
        @"(?<![\w+])\+[1-9]\d{7,14}(?!\w)",
        Options);

    private static readonly Regex NorthAmericanPhonePattern = new(
        @"(?<![\w.-])(?:\+?1[ .-]?)?\(?\d{3}\)?[ .-]\d{3}[ .-]\d{4}(?!\w)",
        Options);

    private readonly IReadOnlyList<CustomDetector> _custom;

    public RegexRedactor(IEnumerable<CustomRedactionPattern>? customPatterns = null)
    {
        var detectors = new List<CustomDetector>();
        foreach (var pattern in customPatterns ?? [])
        {
            if (string.IsNullOrWhiteSpace(pattern.Pattern))
            {
                continue;
            }

            var name = string.IsNullOrWhiteSpace(pattern.Name)
                ? "CUSTOM"
                : Regex.Replace(pattern.Name.Trim().ToUpperInvariant(), "[^A-Z0-9_]", "_");
            detectors.Add(new CustomDetector(name, new Regex(pattern.Pattern, Options)));
        }

        _custom = detectors;
    }

    public RedactionResult Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return RedactionResult.Empty(text ?? string.Empty);
        }

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var value = text;

        value = Apply(value, ApiKeyPattern, RedactionCategories.ApiKey, counts);
        value = Apply(value, JwtPattern, RedactionCategories.Jwt, counts);
        value = Apply(value, EmailPattern, RedactionCategories.Email, counts);
        value = ApplyValidated(value, CardCandidatePattern, RedactionCategories.Card, counts, IsLuhnValid);
        value = ApplyValidated(value, IbanCandidatePattern, RedactionCategories.Iban, counts, IsIbanValid);
        value = Apply(value, E164PhonePattern, RedactionCategories.Phone, counts);
        value = Apply(value, NorthAmericanPhonePattern, RedactionCategories.Phone, counts);

        foreach (var detector in _custom)
        {
            value = Apply(value, detector.Pattern, detector.Name, counts);
        }

        return new RedactionResult(value, counts.Values.Sum(), counts);
    }

    private static string Apply(
        string value,
        Regex pattern,
        string category,
        Dictionary<string, int> counts)
    {
        return pattern.Replace(value, match =>
        {
            Increment(counts, category);
            return Marker(category);
        });
    }

    private static string ApplyValidated(
        string value,
        Regex pattern,
        string category,
        Dictionary<string, int> counts,
        Func<string, bool> validate)
    {
        return pattern.Replace(value, match =>
        {
            if (!validate(match.Value))
            {
                return match.Value;
            }

            Increment(counts, category);
            return Marker(category);
        });
    }

    private static void Increment(Dictionary<string, int> counts, string category) =>
        counts[category] = counts.TryGetValue(category, out var current) ? current + 1 : 1;

    private static string Marker(string category) => $"[REDACTED:{category}]";

    /// <summary>Luhn checksum used to avoid redacting arbitrary long digit strings.</summary>
    public static bool IsLuhnValid(string candidate)
    {
        var digits = candidate.Where(char.IsAsciiDigit).ToArray();
        if (digits.Length is < 13 or > 19)
        {
            return false;
        }

        var sum = 0;
        var doubleDigit = false;
        for (var index = digits.Length - 1; index >= 0; index--)
        {
            var digit = digits[index] - '0';
            if (doubleDigit)
            {
                digit *= 2;
                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            sum += digit;
            doubleDigit = !doubleDigit;
        }

        return sum % 10 == 0;
    }

    /// <summary>ISO 13616 mod-97 check. Returns false for anything that is not a real IBAN.</summary>
    public static bool IsIbanValid(string candidate)
    {
        var normalized = new StringBuilder(candidate.Length);
        foreach (var character in candidate.ToUpperInvariant())
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                normalized.Append(character);
            }
        }

        if (normalized.Length < 15 || normalized.Length > 34)
        {
            return false;
        }

        // Move the first four characters to the end, then convert letters A=10..Z=35.
        var rearranged = normalized.ToString(4, normalized.Length - 4) + normalized.ToString(0, 4);
        var remainder = 0;
        foreach (var character in rearranged)
        {
            var value = char.IsAsciiDigit(character) ? character - '0' : character - 'A' + 10;
            if (value >= 10)
            {
                remainder = (remainder * 100 + value) % 97;
            }
            else
            {
                remainder = (remainder * 10 + value) % 97;
            }
        }

        return remainder == 1;
    }

    private sealed record CustomDetector(string Name, Regex Pattern);
}
