namespace TokenGate.Evaluation.Redaction;

/// <summary>Configuration for best-effort payload redaction.</summary>
public sealed class RedactionOptions
{
    /// <summary>Additional application-specific patterns, applied after the built-in detectors.</summary>
    public List<CustomRedactionPattern> CustomPatterns { get; set; } = [];
}

/// <summary>A named regular expression used to redact application-specific secrets.</summary>
public sealed class CustomRedactionPattern
{
    public string Name { get; set; } = string.Empty;

    public string Pattern { get; set; } = string.Empty;
}

/// <summary>Built-in redaction categories. These strings appear in replacement markers.</summary>
public static class RedactionCategories
{
    public const string Email = "EMAIL";
    public const string Phone = "PHONE";
    public const string Card = "CARD";
    public const string ApiKey = "API_KEY";
    public const string Jwt = "JWT";
    public const string Iban = "IBAN";
}

/// <summary>The redacted text plus counts used for payload metadata and corpus scoring.</summary>
public sealed record RedactionResult(
    string Text,
    int Count,
    IReadOnlyDictionary<string, int> Categories)
{
    public static RedactionResult Empty(string text) =>
        new(text, 0, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
}

/// <summary>Redacts sensitive values before a payload is persisted or displayed.</summary>
public interface IRedactor
{
    RedactionResult Redact(string? text);
}
