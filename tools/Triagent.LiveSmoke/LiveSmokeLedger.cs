using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Triagent.LiveSmoke;

public sealed record LiveSmokeLedgerEntry(
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp,
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("promptTokens")] int PromptTokens,
    [property: JsonPropertyName("completionTokens")] int CompletionTokens,
    [property: JsonPropertyName("estimatedUsd")] decimal EstimatedUsd,
    [property: JsonPropertyName("capUsd")] decimal CapUsd,
    [property: JsonPropertyName("cumulativeUsd")] decimal CumulativeUsd);

public sealed record LiveSmokeLedgerReadResult(decimal TotalUsd, IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

public static class LiveSmokeLedger
{
    public static LiveSmokeLedgerReadResult ReadTotal(string path)
    {
        if (!File.Exists(path)) return new LiveSmokeLedgerReadResult(0m, []);
        var total = 0m;
        var lineNumber = 0;
        try
        {
            foreach (var rawLine in File.ReadLines(path))
            {
                lineNumber++;
                var line = rawLine.Trim();
                if (line.Length == 0) continue;
                using var document = JsonDocument.Parse(line);
                if (document.RootElement.ValueKind != JsonValueKind.Object ||
                    !document.RootElement.TryGetProperty("estimatedUsd", out var usdElement) ||
                    usdElement.ValueKind != JsonValueKind.Number ||
                    !usdElement.TryGetDecimal(out var usd) ||
                    usd < 0m)
                    return new LiveSmokeLedgerReadResult(0m, [$"Spend ledger line {lineNumber} is missing a valid non-negative estimatedUsd."]);
                total += usd;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new LiveSmokeLedgerReadResult(0m, [$"Spend ledger could not be read safely (line {Math.Max(1, lineNumber)}): {exception.GetType().Name}."]);
        }
        return new LiveSmokeLedgerReadResult(Math.Round(total, 8, MidpointRounding.AwayFromZero), []);
    }

    public static void Append(string path, LiveSmokeLedgerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(entry);
        File.AppendAllText(path, json + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
