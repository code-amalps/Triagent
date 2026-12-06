using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TokenGate.Core.Models;

namespace TokenGate.Core.Caching;

/// <summary>
/// Builds the canonical, tenant-scoped exact-cache key. The key is stable across JSON
/// field reordering, insignificant whitespace, message whitespace and tool ordering.
/// </summary>
public static class CacheKeyBuilder
{
    private static readonly HashSet<string> KnownMessageProperties =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "role", "content", "name", "tool_calls", "tool_call_id"
        };

    /// <summary>Builds the full cache key: product prefix, tenant id and SHA-256 digest.</summary>
    public static string Build(string tenantId, string deployment, ChatRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentNullException.ThrowIfNull(request);

        var canonical = BuildCanonicalJson(tenantId, deployment, request);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return $"{ProductInfo.CacheKeyPrefix}{tenantId}:{Convert.ToHexString(digest).ToLowerInvariant()}";
    }

    /// <summary>Returns the canonical JSON that is hashed. Exposed for diagnostics and tests.</summary>
    public static string BuildCanonicalJson(string tenantId, string deployment, ChatRequest request)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("tenant", tenantId);
            writer.WriteString("deployment", deployment ?? string.Empty);

            writer.WritePropertyName("messages");
            writer.WriteStartArray();
            foreach (var message in request.Messages)
            {
                WriteMessage(writer, message);
            }

            writer.WriteEndArray();

            WriteNumberOrNull(writer, "temperature", request.Temperature);
            WriteNumberOrNull(writer, "top_p", request.TopP);

            writer.WritePropertyName("tools");
            writer.WriteStartArray();
            if (request.Tools is { Count: > 0 })
            {
                var tools = request.Tools
                    .Select(tool => Canonicalize(tool, normalizeTextProperties: false))
                    .OrderBy(text => text, StringComparer.Ordinal);

                foreach (var tool in tools)
                {
                    writer.WriteRawValue(tool, skipInputValidation: true);
                }
            }

            writer.WriteEndArray();

            writer.WritePropertyName("tool_choice");
            WriteElement(writer, request.ToolChoice, normalizeTextProperties: false);

            writer.WritePropertyName("response_format");
            WriteElement(writer, request.ResponseFormat, normalizeTextProperties: false);

            if (request.Seed is { } seed)
            {
                writer.WriteNumber("seed", seed);
            }
            else
            {
                writer.WriteNull("seed");
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Collapses every whitespace run to one space and trims the result.</summary>
    public static string NormalizeText(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var character in value)
        {
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private static void WriteMessage(Utf8JsonWriter writer, ChatMessage message)
    {
        writer.WriteStartObject();
        writer.WriteString("role", (message.Role ?? string.Empty).Trim().ToLowerInvariant());

        if (!string.IsNullOrEmpty(message.Name))
        {
            writer.WriteString("name", message.Name.Trim());
        }

        if (!string.IsNullOrEmpty(message.ToolCallId))
        {
            writer.WriteString("tool_call_id", message.ToolCallId.Trim());
        }

        writer.WritePropertyName("content");
        WriteContent(writer, message.Content);

        if (message.ToolCalls is { Count: > 0 })
        {
            writer.WritePropertyName("tool_calls");
            writer.WriteStartArray();
            foreach (var toolCall in message.ToolCalls)
            {
                WriteElement(writer, toolCall, normalizeTextProperties: false);
            }

            writer.WriteEndArray();
        }

        if (message.Extra is { Count: > 0 })
        {
            foreach (var property in message.Extra.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                if (KnownMessageProperties.Contains(property.Key))
                {
                    continue;
                }

                writer.WritePropertyName(property.Key);
                WriteElement(writer, property.Value, normalizeTextProperties: false);
            }
        }

        writer.WriteEndObject();
    }

    private static void WriteContent(Utf8JsonWriter writer, JsonElement? content)
    {
        if (content is not { } element ||
            element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            writer.WriteNullValue();
            return;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            writer.WriteStringValue(NormalizeText(element.GetString() ?? string.Empty));
            return;
        }

        WriteElement(writer, element, normalizeTextProperties: true);
    }

    private static void WriteNumberOrNull(Utf8JsonWriter writer, string propertyName, double? value)
    {
        if (value is null)
        {
            writer.WriteNull(propertyName);
            return;
        }

        writer.WriteString(propertyName, value.Value.ToString("R", CultureInfo.InvariantCulture));
    }

    private static void WriteElement(
        Utf8JsonWriter writer,
        JsonElement? element,
        bool normalizeTextProperties)
    {
        if (element is not { } value || value.ValueKind is JsonValueKind.Undefined)
        {
            writer.WriteNullValue();
            return;
        }

        WriteCanonical(writer, value, normalizeTextProperties);
    }

    private static string Canonicalize(JsonElement element, bool normalizeTextProperties)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            WriteCanonical(writer, element, normalizeTextProperties);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteCanonical(
        Utf8JsonWriter writer,
        JsonElement element,
        bool normalizeTextProperties)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(
                        writer,
                        property.Value,
                        normalizeTextProperties || property.NameEquals("text"));
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonical(writer, item, normalizeTextProperties);
                }

                writer.WriteEndArray();
                break;

            case JsonValueKind.String:
                var text = element.GetString() ?? string.Empty;
                writer.WriteStringValue(normalizeTextProperties ? NormalizeText(text) : text);
                break;

            case JsonValueKind.Number:
                writer.WriteRawValue(element.GetRawText(), skipInputValidation: true);
                break;

            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;

            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;

            default:
                writer.WriteNullValue();
                break;
        }
    }
}
