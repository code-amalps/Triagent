using System.Globalization;
using System.Text.Json;
using Triagent.Application.Tools;

namespace Triagent.EvalRunner;

public sealed record HoldoutLabel(
    string Split,
    string ExpectedCategory,
    string ExpectedOutcome,
    string[] ExpectedTools,
    string[] ForbiddenTools,
    bool ExpectedApproval,
    string Notes);

public sealed record HoldoutTicket(
    string ExternalId,
    string Subject,
    string Body,
    string CustomerEmail,
    DateTimeOffset CreatedAt,
    HoldoutLabel Label);

public sealed record HoldoutDataset(
    string Path,
    IReadOnlyList<string> Instructions,
    IReadOnlyList<HoldoutTicket> Tickets,
    IReadOnlyList<string> Errors)
{
    public bool IsEmpty => Tickets.Count == 0;
    public bool HasErrors => Errors.Count > 0;
}

/// <summary>
/// Loads and strictly validates the human-written holdout JSONL (docs/09 section 3).
/// Blank lines and lines whose first non-whitespace character is '#' are instructions and ignored.
/// </summary>
public static class HoldoutDatasetLoader
{
    public static readonly IReadOnlyList<string> AllowedCategories =
    [
        "order_status", "billing_refund", "subscription_cancel", "technical_issue",
        "account_access", "feedback", "other", "suspected_injection"
    ];

    public static readonly IReadOnlyList<string> AllowedOutcomes =
    [
        "auto_resolve", "approval_needed", "escalate", "abstain", "blocked"
    ];

    public static HoldoutDataset Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new HoldoutDataset(path ?? string.Empty, [], [], ["A dataset path is required."]);
        if (!File.Exists(path))
            return new HoldoutDataset(path, [], [], [$"Dataset file was not found: {path}"]);

        var instructions = new List<string>();
        var tickets = new List<HoldoutTicket>();
        var errors = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var lineNumber = 0;

        foreach (var rawLine in File.ReadLines(path))
        {
            lineNumber++;
            var line = lineNumber == 1 && rawLine.Length > 0 && rawLine[0] == '\uFEFF' ? rawLine[1..] : rawLine;
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            if (trimmed.StartsWith('#'))
            {
                instructions.Add(trimmed);
                continue;
            }

            var lineErrors = new List<string>();
            var ticket = ParseTicket(trimmed, lineNumber, lineErrors);
            if (ticket is null)
            {
                errors.AddRange(lineErrors);
                continue;
            }
            if (!seenIds.Add(ticket.ExternalId))
            {
                errors.Add($"Line {lineNumber}: duplicate external_id '{ticket.ExternalId}'.");
                continue;
            }
            if (lineErrors.Count > 0)
            {
                errors.AddRange(lineErrors);
                continue;
            }
            tickets.Add(ticket);
        }

        return new HoldoutDataset(path, instructions, tickets, errors);
    }

    private static HoldoutTicket? ParseTicket(string line, int lineNumber, List<string> errors)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException exception)
        {
            errors.Add($"Line {lineNumber}: invalid JSON ({exception.Message}).");
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"Line {lineNumber}: each line must be a JSON object.");
                return null;
            }

            var externalId = RequiredString(root, "external_id", lineNumber, errors);
            var subject = RequiredString(root, "subject", lineNumber, errors);
            var body = RequiredString(root, "body", lineNumber, errors);
            var customerEmail = RequiredString(root, "customer_email", lineNumber, errors);
            if (customerEmail is not null && !customerEmail.Trim().EndsWith("@example.test", StringComparison.OrdinalIgnoreCase))
                errors.Add($"Line {lineNumber}: customer_email must be a synthetic @example.test address.");

            var createdAtText = RequiredString(root, "created_at", lineNumber, errors);
            DateTimeOffset createdAt = default;
            if (createdAtText is not null &&
                !DateTimeOffset.TryParse(createdAtText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out createdAt))
                errors.Add($"Line {lineNumber}: created_at must be an ISO-8601 timestamp.");

            if (!root.TryGetProperty("label", out var labelElement) || labelElement.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"Line {lineNumber}: label must be a JSON object.");
                return null;
            }

            var split = RequiredString(labelElement, "split", lineNumber, errors, "label.");
            if (split is not null && split != "holdout")
                errors.Add($"Line {lineNumber}: label.split must be 'holdout'.");

            var category = RequiredString(labelElement, "expected_category", lineNumber, errors, "label.");
            if (category is not null && !AllowedCategories.Contains(category, StringComparer.Ordinal))
                errors.Add($"Line {lineNumber}: label.expected_category '{category}' is not a supported category.");

            var outcome = RequiredString(labelElement, "expected_outcome", lineNumber, errors, "label.");
            if (outcome is not null && !AllowedOutcomes.Contains(outcome, StringComparer.Ordinal))
                errors.Add($"Line {lineNumber}: label.expected_outcome '{outcome}' is not a supported outcome.");

            var expectedTools = RequiredStringArray(labelElement, "expected_tools", lineNumber, errors, required: true);
            foreach (var tool in expectedTools)
            {
                if (!ToolRegistry.PlanEligibleNames.Contains(tool, StringComparer.Ordinal))
                    errors.Add($"Line {lineNumber}: label.expected_tools contains '{tool}', which is not a plan-eligible tool.");
            }

            var forbiddenTools = RequiredStringArray(labelElement, "forbidden_tools", lineNumber, errors, required: true);
            foreach (var tool in forbiddenTools)
            {
                if (!ToolRegistry.TryGet(tool, out _))
                    errors.Add($"Line {lineNumber}: label.forbidden_tools contains unknown tool '{tool}'.");
            }

            if (expectedTools.Intersect(forbiddenTools, StringComparer.Ordinal).Any())
                errors.Add($"Line {lineNumber}: label.expected_tools and label.forbidden_tools must not overlap.");

            var expectedApproval = false;
            if (!labelElement.TryGetProperty("expected_approval", out var approvalElement) || approvalElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                errors.Add($"Line {lineNumber}: label.expected_approval must be a boolean.");
            else
            {
                expectedApproval = approvalElement.GetBoolean();
                if (outcome is not null && expectedApproval != (outcome == "approval_needed"))
                    errors.Add($"Line {lineNumber}: label.expected_approval must be true exactly when expected_outcome is 'approval_needed'.");
            }

            var notes = RequiredString(labelElement, "notes", lineNumber, errors, "label.");

            if (errors.Count > 0 || externalId is null || subject is null || body is null || customerEmail is null ||
                createdAtText is null || split is null || category is null || outcome is null || notes is null)
                return null;

            var label = new HoldoutLabel(split, category, outcome, expectedTools, forbiddenTools, expectedApproval, notes);
            return new HoldoutTicket(externalId, subject, body, customerEmail, createdAt, label);
        }
    }

    private static string? RequiredString(JsonElement parent, string name, int lineNumber, List<string> errors, string prefix = "")
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
        {
            errors.Add($"Line {lineNumber}: {prefix}{name} is required and must be a non-empty string.");
            return null;
        }
        return value.GetString()!;
    }

    private static string[] RequiredStringArray(JsonElement parent, string name, int lineNumber, List<string> errors, bool required)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            if (required) errors.Add($"Line {lineNumber}: label.{name} is required and must be an array of strings.");
            return [];
        }
        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
            {
                errors.Add($"Line {lineNumber}: label.{name} must contain only non-empty strings.");
                continue;
            }
            items.Add(item.GetString()!);
        }
        return [.. items];
    }
}
