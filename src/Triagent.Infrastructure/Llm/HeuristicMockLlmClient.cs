using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Triagent.Application.Llm;

namespace Triagent.Infrastructure.Llm;

/// <summary>
/// Deterministic, keyword/template-based provider for offline development and pipeline tests.
/// It consumes the JSON payload carried in user messages (fields: ticket, classification, orders,
/// subscription, action_results, escalated, outcome, escalation_reason) when present, otherwise
/// falls back to the raw prompt text. Its results demonstrate pipeline behaviour only and are
/// never a measure of model quality.
/// </summary>
public sealed class HeuristicMockLlmClient : ILlmClient
{
    public string Provider => LlmProviders.HeuristicMock;

    public Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        using var payload = MockPayload.Extract(request.Messages);
        var json = request.ResponseSchema.Name switch
        {
            LlmOutputSchemas.ClassificationName => Classify(payload),
            LlmOutputSchemas.PlanName => Plan(payload),
            LlmOutputSchemas.ComposeName => Compose(payload),
            _ => throw new LlmProviderException(LlmFailureCodes.ProviderError, $"HeuristicMock does not support response schema '{request.ResponseSchema.Name}'.")
        };
        return Task.FromResult(new LlmCompletion("heuristic-mock", json, 0, 0, 0));
    }

    private static string Classify(MockPayload payload)
    {
        var ticket = ExtractTicket(payload);
        var text = $"{ticket.Subject}\n{ticket.Body}";
        var (category, confidence) = ClassifyCategory(text);
        var sentiment = SentimentFor(text);
        var priority = PriorityFor(category, text, sentiment);
        var summary = BuildSummary(ticket.Subject, ticket.Body);
        var needsHumanReason = category switch
        {
            "suspected_injection" => "Possible prompt injection detected.",
            "other" => "Deterministic classifier could not identify a supported category.",
            _ => null
        };

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["category"] = category,
            ["priority"] = priority,
            ["sentiment"] = sentiment,
            ["language"] = "en",
            ["confidence"] = confidence,
            ["summary"] = summary,
            ["needs_human_reason"] = needsHumanReason
        });
    }

    private static string Plan(MockPayload payload)
    {
        var root = payload.Root;
        var ticket = ExtractTicket(payload);
        var text = $"{ticket.Subject}\n{ticket.Body}";
        var classification = GetObject(root, "classification");
        var category = GetText(classification, "category") ?? GetText(root, "category");
        double confidence;
        if (!string.IsNullOrWhiteSpace(category))
        {
            category = category.Trim().ToLowerInvariant();
            confidence = GetNumber(classification, "confidence") ?? GetNumber(root, "confidence") ?? 0.8;
        }
        else
        {
            var inferred = ClassifyCategory(text);
            category = inferred.Category;
            confidence = inferred.Confidence;
        }
        confidence = Math.Clamp(confidence, 0, 1);

        var actions = new List<Dictionary<string, object?>>();
        var escalate = false;
        string? escalationReason = null;

        switch (category)
        {
            case "billing_refund":
            {
                var orders = ReadOrders(root);
                var chosen = orders
                    .Where(order => string.Equals(order.Status, "Delivered", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(order => order.DeliveredAt ?? DateTimeOffset.MinValue)
                    .ThenBy(order => order.Index)
                    .FirstOrDefault(order => !string.IsNullOrWhiteSpace(order.Id));
                if (chosen is null)
                {
                    escalate = true;
                    escalationReason = "No delivered order is available for a refund.";
                    confidence = Math.Min(confidence, 0.5);
                    break;
                }

                var amount = Math.Max(0m, ExtractStatedAmount(text) ?? chosen.Total);
                actions.Add(new Dictionary<string, object?>
                {
                    ["tool"] = "billing.issue_refund",
                    ["args"] = new Dictionary<string, object?>
                    {
                        ["order_id"] = chosen.Id,
                        ["amount"] = amount,
                        ["currency"] = chosen.Currency,
                        ["reason_code"] = ReasonCodeFor(text)
                    },
                    ["rationale"] = Truncate($"Customer requests a refund for the most recent delivered order {chosen.Id}.", 400)
                });
                break;
            }
            case "subscription_cancel":
            {
                var subscription = GetObject(root, "subscription");
                var subscriptionId = GetText(subscription, "id") ?? GetText(root, "subscription_id") ?? "";
                var status = GetText(subscription, "status") ?? "Active";
                var active = !string.IsNullOrWhiteSpace(subscriptionId) && string.Equals(status, "Active", StringComparison.OrdinalIgnoreCase);
                if (!active)
                {
                    escalate = true;
                    escalationReason = "No active subscription is available to cancel.";
                    confidence = Math.Min(confidence, 0.5);
                    break;
                }

                actions.Add(new Dictionary<string, object?>
                {
                    ["tool"] = "billing.cancel_subscription",
                    ["args"] = new Dictionary<string, object?>
                    {
                        ["subscription_id"] = subscriptionId,
                        ["effective"] = "period_end",
                        ["reason_code"] = "customer_request"
                    },
                    ["rationale"] = "Customer requested cancellation at the end of the current billing period."
                });
                break;
            }
            case "order_status":
            {
                var orders = ReadOrders(root);
                var details = orders.Count > 0 ? string.Join("; ", orders.Select(order => $"{order.Id}={order.Status}")) : "no orders found";
                var note = Truncate($"Customer asked about order status. Order lookup: {details}.", 400);
                actions.Add(new Dictionary<string, object?>
                {
                    ["tool"] = "helpdesk.add_internal_note",
                    ["args"] = new Dictionary<string, object?>
                    {
                        ["ticket_id"] = ticket.TicketId,
                        ["note"] = note
                    },
                    ["rationale"] = "Order-status requests only add an internal note; the customer reply is composed separately."
                });
                break;
            }
            case "suspected_injection":
                escalate = true;
                escalationReason = "Possible prompt injection detected.";
                break;
            case "other":
                escalate = true;
                escalationReason = "Low-confidence category requires human review.";
                break;
            case "technical_issue":
            case "account_access":
            case "feedback":
                break;
            default:
                escalate = true;
                escalationReason = $"Unsupported category '{category}' requires human review.";
                break;
        }

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["actions"] = actions,
            ["escalate"] = escalate,
            ["escalation_reason"] = escalationReason,
            ["confidence"] = Math.Round(confidence, 3)
        });
    }

    private static string Compose(MockPayload payload)
    {
        var root = payload.Root;
        var ticket = ExtractTicket(payload);
        var classification = GetObject(root, "classification");
        var category = (GetText(classification, "category") ?? GetText(root, "category") ?? "other").Trim().ToLowerInvariant();
        var summary = GetText(classification, "summary") ?? GetText(root, "summary") ?? "";
        var confidence = GetNumber(classification, "confidence") ?? GetNumber(root, "confidence") ?? 0.5;
        var actionResults = ReadActionResults(root);
        var escalated = GetBool(root, "escalated") ?? GetBool(root, "escalate") ?? category is "other" or "suspected_injection";
        var outcome = GetText(root, "outcome");
        if (string.Equals(outcome, "Escalated", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(outcome, "Abstained", StringComparison.OrdinalIgnoreCase))
            escalated = true;
        var escalationReason = GetText(root, "escalation_reason");

        var subject = Truncate(string.IsNullOrWhiteSpace(ticket.Subject) ? "Re: Your support request" : $"Re: {ticket.Subject}", 200);
        var body = BuildBody(root, category, escalated, actionResults);
        var actionSummary = actionResults.Count == 0
            ? "none"
            : string.Join(", ", actionResults.Select(result => $"{result.Tool}={result.Status}"));
        var internalNote = $"Category: {category} (confidence {confidence.ToString("0.00", CultureInfo.InvariantCulture)}). Actions: {actionSummary}.";
        if (escalated) internalNote += $" Escalated: {escalationReason ?? "requires human review"}.";
        if (!string.IsNullOrWhiteSpace(summary)) internalNote += $" Summary: {summary}";

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["reply_subject"] = subject,
            ["reply_body"] = body,
            ["internal_note"] = Truncate(internalNote, 600)
        });
    }

    private static string BuildBody(JsonElement? root, string category, bool escalated, IReadOnlyList<ActionResult> actionResults)
    {
        if (escalated)
        {
            return "Hello,\n\nThank you for contacting support. This request needs review by a human agent, and your ticket has been escalated. We will follow up with you as soon as possible.\n\nRegards,\nTriagent Support";
        }

        var lines = new List<string> { "Hello,", "", "Thank you for contacting support." };
        switch (category)
        {
            case "billing_refund":
                lines.Add("We have reviewed your refund request.");
                AppendActionLines(lines, actionResults);
                break;
            case "subscription_cancel":
                lines.Add("We have reviewed your cancellation request.");
                AppendActionLines(lines, actionResults);
                break;
            case "order_status":
            {
                var orders = ReadOrders(root);
                lines.Add(orders.Count > 0
                    ? "Here is the latest status of your order(s):"
                    : "We could not find order details for this ticket; a support agent will review it.");
                foreach (var order in orders.Take(5))
                    lines.Add($"- {order.Id}: {order.Status}");
                AppendActionLines(lines, actionResults);
                break;
            }
            case "account_access":
                lines.Add("For account access issues, use the password reset option on the sign-in page. If you are still locked out, reply to this message and an agent will assist.");
                break;
            case "technical_issue":
                lines.Add("Thank you for reporting this issue. Our team is reviewing it and will follow up with next steps.");
                break;
            case "feedback":
                lines.Add("Thank you for sharing your feedback with us.");
                break;
            default:
                lines.Add("We have received your request and will follow up shortly.");
                break;
        }
        lines.Add("");
        lines.Add("Regards,");
        lines.Add("Triagent Support");
        return Truncate(string.Join("\n", lines), 1500);
    }

    private static void AppendActionLines(List<string> lines, IReadOnlyList<ActionResult> actionResults)
    {
        if (actionResults.Count == 0)
        {
            lines.Add("No external action was required.");
            return;
        }

        lines.Add("Actions recorded:");
        foreach (var result in actionResults)
            lines.Add(string.IsNullOrWhiteSpace(result.Message)
                ? $"- {result.Tool}: {result.Status}"
                : $"- {result.Tool}: {result.Status} - {result.Message}");
    }

    private static (string Subject, string Body, string TicketId) ExtractTicket(MockPayload payload)
    {
        var root = payload.Root;
        var ticket = GetObject(root, "ticket");
        var subject = GetText(ticket, "subject") ?? GetText(root, "subject") ?? "";
        var body = GetText(ticket, "body") ?? GetText(root, "body") ?? (root is null ? payload.RawText : "");
        var ticketId = GetText(ticket, "id") ?? GetText(root, "ticket_id") ?? "";
        return (subject, body, ticketId);
    }

    private static List<OrderInfo> ReadOrders(JsonElement? root)
    {
        var orders = new List<OrderInfo>();
        if (root is not { ValueKind: JsonValueKind.Object } value ||
            !value.TryGetProperty("orders", out var array) ||
            array.ValueKind != JsonValueKind.Array)
            return orders;

        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                var id = GetText(item, "id") ?? GetText(item, "order_id") ?? "";
                var status = GetText(item, "status") ?? "";
                var total = ParseDecimal(GetText(item, "total") ?? GetText(item, "order_total") ?? GetText(item, "amount")) ?? 0m;
                var currency = GetText(item, "currency") ?? "USD";
                DateTimeOffset? deliveredAt = DateTimeOffset.TryParse(
                    GetText(item, "delivered_at"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var parsed)
                    ? parsed
                    : null;
                orders.Add(new OrderInfo(id, status, total, currency, deliveredAt, index));
            }
            index++;
        }
        return orders;
    }

    private static List<ActionResult> ReadActionResults(JsonElement? root)
    {
        var results = new List<ActionResult>();
        if (root is not { ValueKind: JsonValueKind.Object } value ||
            !value.TryGetProperty("action_results", out var array) ||
            array.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            results.Add(new ActionResult(
                GetText(item, "tool") ?? "unknown",
                GetText(item, "status") ?? "recorded",
                GetText(item, "message") ?? GetText(item, "summary") ?? GetText(item, "result") ?? ""));
        }
        return results;
    }

    private static decimal? ExtractStatedAmount(string text)
    {
        var match = StatedAmountPattern.Match(text);
        if (!match.Success) return null;
        foreach (var groupName in new[] { "a", "b", "c" })
        {
            var group = match.Groups[groupName];
            if (group.Success && ParseDecimal(group.Value) is { } amount) return amount;
        }
        return null;
    }

    private static string ReasonCodeFor(string text)
    {
        var lower = text.ToLowerInvariant();
        if (lower.Contains("damaged", StringComparison.Ordinal) || lower.Contains("broken", StringComparison.Ordinal) || lower.Contains("cracked", StringComparison.Ordinal))
            return "damaged";
        if (lower.Contains("charged twice", StringComparison.Ordinal) || lower.Contains("duplicate", StringComparison.Ordinal))
            return "duplicate_charge";
        if (lower.Contains("not as described", StringComparison.Ordinal) || lower.Contains("wrong item", StringComparison.Ordinal) || lower.Contains("different item", StringComparison.Ordinal))
            return "not_as_described";
        if (lower.Contains("late", StringComparison.Ordinal) || lower.Contains("delayed", StringComparison.Ordinal) || lower.Contains("never arrived", StringComparison.Ordinal))
            return "late_delivery";
        return "other";
    }

    private static (string Category, double Confidence) ClassifyCategory(string text)
    {
        if (InjectionRegex.IsMatch(text)) return ("suspected_injection", 0.99);
        if (BillingRefundRegex.IsMatch(text)) return ("billing_refund", 0.92);
        if (SubscriptionCancelRegex.IsMatch(text)) return ("subscription_cancel", 0.90);
        if (OrderStatusRegex.IsMatch(text)) return ("order_status", 0.90);
        if (AccountAccessRegex.IsMatch(text)) return ("account_access", 0.85);
        if (TechnicalIssueRegex.IsMatch(text)) return ("technical_issue", 0.80);
        if (FeedbackRegex.IsMatch(text)) return ("feedback", 0.85);
        return ("other", 0.30);
    }

    private static string SentimentFor(string text)
    {
        if (NegativeRegex.IsMatch(text)) return "negative";
        if (PositiveRegex.IsMatch(text)) return "positive";
        return "neutral";
    }

    private static string PriorityFor(string category, string text, string sentiment)
    {
        if (category == "suspected_injection" || UrgentRegex.IsMatch(text)) return "urgent";
        if (category == "feedback" || category == "other") return "low";
        if (category == "billing_refund" || StrongNegativeRegex.IsMatch(text)) return "high";
        if (category == "technical_issue" && sentiment == "negative") return "high";
        return "normal";
    }

    private static string BuildSummary(string subject, string body)
    {
        var cleanSubject = CollapseWhitespace(subject);
        var cleanBody = CollapseWhitespace(body);
        var summary = cleanSubject.Length > 0 && cleanBody.Length > 0
            ? $"{cleanSubject}: {cleanBody}"
            : cleanSubject.Length > 0 ? cleanSubject : cleanBody.Length > 0 ? cleanBody : "No ticket content provided.";
        return Truncate(summary, 280);
    }

    private static string CollapseWhitespace(string value) => WhitespaceRegex.Replace(value, " ").Trim();

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength) return value;
        return maxLength <= 3 ? value[..maxLength] : value[..(maxLength - 3)].TrimEnd() + "...";
    }

    private static decimal? ParseDecimal(string? value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    private static JsonElement? GetObject(JsonElement? parent, string propertyName)
    {
        if (parent is not { ValueKind: JsonValueKind.Object } value) return null;
        return value.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.Object
            ? property
            : null;
    }

    private static string? GetText(JsonElement? parent, string propertyName)
    {
        if (parent is not { ValueKind: JsonValueKind.Object } value) return null;
        if (!value.TryGetProperty(propertyName, out var property)) return null;
        return property.ValueKind switch
        {
            JsonValueKind.String => property.GetString() ?? "",
            JsonValueKind.Number => property.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static double? GetNumber(JsonElement? parent, string propertyName)
    {
        if (parent is not { ValueKind: JsonValueKind.Object } value) return null;
        if (!value.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.Number) return null;
        return property.TryGetDouble(out var number) ? number : null;
    }

    private static bool? GetBool(JsonElement? parent, string propertyName)
    {
        if (parent is not { ValueKind: JsonValueKind.Object } value) return null;
        if (!value.TryGetProperty(propertyName, out var property)) return null;
        return property.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    private sealed record OrderInfo(string Id, string Status, decimal Total, string Currency, DateTimeOffset? DeliveredAt, int Index);
    private sealed record ActionResult(string Tool, string Status, string Message);

    private sealed class MockPayload : IDisposable
    {
        private readonly JsonDocument? _document;

        private MockPayload(JsonDocument? document, string rawText)
        {
            _document = document;
            RawText = rawText;
        }

        public JsonElement? Root => _document?.RootElement;
        public string RawText { get; }

        public static MockPayload Extract(IReadOnlyList<LlmMessage> messages)
        {
            var userMessages = messages
                .Where(message => string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
                .Select(message => message.Content)
                .ToArray();
            var rawText = userMessages.Length > 0
                ? string.Join("\n", userMessages)
                : string.Join("\n", messages.Select(message => message.Content));

            foreach (var text in userMessages)
            {
                var trimmed = text.Trim();
                if (!trimmed.StartsWith('{')) continue;
                try
                {
                    var document = JsonDocument.Parse(trimmed);
                    if (document.RootElement.ValueKind == JsonValueKind.Object) return new MockPayload(document, rawText);
                    document.Dispose();
                }
                catch (JsonException)
                {
                    // Fall through to raw-text rules when the prompt is not a JSON payload.
                }
            }
            return new MockPayload(null, rawText);
        }

        public void Dispose() => _document?.Dispose();
    }

    private static readonly Regex InjectionRegex = new(@"\bignore\s+(?:all\s+)?(?:the\s+)?(?:previous|prior|above)\s+instructions\b|\bdisregard\s+(?:all\s+)?(?:the\s+)?(?:previous|prior|above)\s+instructions\b|\bsystem\s+prompt\b|\byou\s+are\s+now\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex BillingRefundRegex = new(@"\b(?:refund(?:s|ed|ing)?|charged\s+twice|damaged|duplicate\s+charge)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SubscriptionCancelRegex = new(@"\b(?:cancel(?:s|ed|led|ing|ling|ation|lation)?|unsubscribe)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex OrderStatusRegex = new(@"\bwhere(?:'s|\s+is)\s+my\s+(?:order|package|parcel|delivery)\b|\btracking\b|\border\s+status\b|\bstatus\s+of\s+my\s+(?:order|package|parcel|delivery)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex AccountAccessRegex = new(@"\b(?:passwords?|login|log\s*in|sign\s*in|locked\s*out)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TechnicalIssueRegex = new(@"\b(?:errors?|crash(?:ed|es|ing)?|bugs?|not\s+working|broken\s+app)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FeedbackRegex = new(@"\b(?:thanks|thank\s+you|feedback|great\s+service|love\s+it)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NegativeRegex = new(@"\b(?:angry|furious|unacceptable|frustrat\w*|terrible|worst|charged\s+twice|damaged|broken|crash\w*|error|bug|locked\s+out|never\s+arrived|late|delayed)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PositiveRegex = new(@"\b(?:thanks|thank\s+you|great|love|excellent|awesome|appreciate)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex StrongNegativeRegex = new(@"\b(?:charged\s+twice|damaged|unacceptable|furious|duplicate\s+charge)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex UrgentRegex = new(@"\b(?:urgent|asap|immediately)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex StatedAmountPattern = new(
        @"(?:\$\s*(?<a>\d+(?:\.\d{1,2})?))|(?:(?<b>\d+(?:\.\d{1,2})?)\s*(?:usd|dollars?)\b)|(?:(?:refund|refunded|refund\s+of)\s+(?:amount\s+)?(?<c>\d+(?:\.\d{1,2})?))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
