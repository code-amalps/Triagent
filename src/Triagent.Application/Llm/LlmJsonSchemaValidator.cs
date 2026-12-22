using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Triagent.Application.Llm;

/// <summary>
/// Validates structured LLM output against the JSON Schema subset used by Triagent's
/// versioned output contracts. Unsupported schema keywords fail closed instead of being ignored.
/// </summary>
public static class LlmJsonSchemaValidator
{
    private static readonly HashSet<string> Annotations = new(StringComparer.Ordinal)
    {
        "$schema", "$id", "title", "description"
    };

    public static IReadOnlyList<string> Validate(string json, string schemaJson)
    {
        var errors = new List<string>();
        JsonDocument? instance = null;
        JsonDocument? schema = null;
        try
        {
            try { instance = JsonDocument.Parse(json); }
            catch (JsonException)
            {
                errors.Add("Output is not valid JSON.");
                return errors;
            }

            try { schema = JsonDocument.Parse(schemaJson); }
            catch (JsonException exception)
            {
                throw new InvalidOperationException("The response schema is not valid JSON.", exception);
            }

            ValidateSchema(schema.RootElement, "$");
            ValidateElement(instance.RootElement, schema.RootElement, "$", errors);
            return errors;
        }
        finally
        {
            instance?.Dispose();
            schema?.Dispose();
        }
    }

    private static void ValidateSchema(JsonElement schema, string path)
    {
        if (schema.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Schema at {path} must be a JSON object.");

        foreach (var keyword in schema.EnumerateObject())
        {
            switch (keyword.Name)
            {
                case var name when Annotations.Contains(name):
                    break;
                case "type":
                    ValidateSchemaTypes(keyword.Value, path);
                    break;
                case "enum":
                    if (keyword.Value.ValueKind != JsonValueKind.Array)
                        throw new InvalidOperationException($"Schema enum at {path} must be an array.");
                    break;
                case "required":
                    if (keyword.Value.ValueKind != JsonValueKind.Array ||
                        keyword.Value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
                        throw new InvalidOperationException($"Schema required at {path} must be an array of strings.");
                    break;
                case "properties":
                    if (keyword.Value.ValueKind != JsonValueKind.Object)
                        throw new InvalidOperationException($"Schema properties at {path} must be an object.");
                    foreach (var property in keyword.Value.EnumerateObject())
                        ValidateSchema(property.Value, $"{path}.{property.Name}");
                    break;
                case "additionalProperties":
                    if (keyword.Value.ValueKind == JsonValueKind.Object)
                        ValidateSchema(keyword.Value, $"{path}.<additionalProperties>");
                    else if (keyword.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new InvalidOperationException($"Schema additionalProperties at {path} must be a boolean or a schema object.");
                    break;
                case "items":
                    ValidateSchema(keyword.Value, $"{path}[]");
                    break;
                case "maxItems":
                case "minItems":
                case "maxLength":
                case "minLength":
                    if (keyword.Value.ValueKind != JsonValueKind.Number || !keyword.Value.TryGetInt32(out var bound) || bound < 0)
                        throw new InvalidOperationException($"Schema keyword '{keyword.Name}' at {path} must be a non-negative integer.");
                    break;
                case "pattern":
                    if (keyword.Value.ValueKind != JsonValueKind.String)
                        throw new InvalidOperationException($"Schema pattern at {path} must be a string.");
                    try { _ = new Regex(keyword.Value.GetString()!, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)); }
                    catch (ArgumentException exception)
                    {
                        throw new InvalidOperationException($"Schema pattern at {path} is not a valid regular expression.", exception);
                    }
                    break;
                case "minimum":
                case "maximum":
                    if (keyword.Value.ValueKind != JsonValueKind.Number)
                        throw new InvalidOperationException($"Schema keyword '{keyword.Name}' at {path} must be a number.");
                    break;
                default:
                    throw new NotSupportedException($"JSON Schema keyword '{keyword.Name}' is not supported by the Triagent validator.");
            }
        }
    }

    private static void ValidateSchemaTypes(JsonElement typeSchema, string path)
    {
        if (typeSchema.ValueKind == JsonValueKind.String)
        {
            EnsureSupportedType(typeSchema.GetString()!, path);
            return;
        }

        if (typeSchema.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in typeSchema.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                    throw new InvalidOperationException($"Schema type at {path} must contain strings.");
                EnsureSupportedType(item.GetString()!, path);
            }
            return;
        }

        throw new InvalidOperationException($"Schema type at {path} must be a string or an array of strings.");
    }

    private static void EnsureSupportedType(string type, string path)
    {
        if (type is not ("object" or "array" or "string" or "number" or "integer" or "boolean" or "null"))
            throw new NotSupportedException($"JSON Schema type '{type}' at {path} is not supported by the Triagent validator.");
    }

    private static void ValidateElement(JsonElement instance, JsonElement schema, string path, List<string> errors)
    {
        if (schema.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"Schema at {path} must be a JSON object.");

        foreach (var keyword in schema.EnumerateObject())
        {
            switch (keyword.Name)
            {
                case var name when Annotations.Contains(name):
                    break;
                case "type":
                    ValidateType(instance, keyword.Value, path, errors);
                    break;
                case "enum":
                    ValidateEnum(instance, keyword.Value, path, errors);
                    break;
                case "required":
                    ValidateRequired(instance, keyword.Value, path, errors);
                    break;
                case "properties":
                    ValidateProperties(instance, keyword.Value, path, errors);
                    break;
                case "additionalProperties":
                    ValidateAdditionalProperties(instance, schema, keyword.Value, path, errors);
                    break;
                case "items":
                    ValidateItems(instance, keyword.Value, path, errors);
                    break;
                case "maxItems":
                    if (instance.ValueKind == JsonValueKind.Array && instance.GetArrayLength() > keyword.Value.GetInt32())
                        errors.Add($"{path}: array must contain at most {keyword.Value.GetInt32()} item(s).");
                    break;
                case "minItems":
                    if (instance.ValueKind == JsonValueKind.Array && instance.GetArrayLength() < keyword.Value.GetInt32())
                        errors.Add($"{path}: array must contain at least {keyword.Value.GetInt32()} item(s).");
                    break;
                case "maxLength":
                    if (instance.ValueKind == JsonValueKind.String && instance.GetString()!.Length > keyword.Value.GetInt32())
                        errors.Add($"{path}: string exceeds maximum length {keyword.Value.GetInt32()}.");
                    break;
                case "minLength":
                    if (instance.ValueKind == JsonValueKind.String && instance.GetString()!.Length < keyword.Value.GetInt32())
                        errors.Add($"{path}: string is shorter than minimum length {keyword.Value.GetInt32()}.");
                    break;
                case "pattern":
                    if (instance.ValueKind == JsonValueKind.String && !Regex.IsMatch(instance.GetString()!, keyword.Value.GetString()!, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                        errors.Add($"{path}: string does not match the required pattern.");
                    break;
                case "minimum":
                    if (instance.ValueKind == JsonValueKind.Number && instance.GetDecimal() < keyword.Value.GetDecimal())
                        errors.Add($"{path}: number is below the minimum {keyword.Value.GetDecimal().ToString(CultureInfo.InvariantCulture)}.");
                    break;
                case "maximum":
                    if (instance.ValueKind == JsonValueKind.Number && instance.GetDecimal() > keyword.Value.GetDecimal())
                        errors.Add($"{path}: number is above the maximum {keyword.Value.GetDecimal().ToString(CultureInfo.InvariantCulture)}.");
                    break;
                default:
                    throw new NotSupportedException($"JSON Schema keyword '{keyword.Name}' is not supported by the Triagent validator.");
            }
        }
    }

    private static void ValidateType(JsonElement instance, JsonElement typeSchema, string path, List<string> errors)
    {
        if (typeSchema.ValueKind == JsonValueKind.String)
        {
            if (!MatchesType(instance, typeSchema.GetString()!))
                errors.Add($"{path}: expected type '{typeSchema.GetString()}' but found {Describe(instance)}.");
            return;
        }

        if (typeSchema.ValueKind == JsonValueKind.Array)
        {
            var allowed = typeSchema.EnumerateArray().Select(item => item.GetString()!).ToArray();
            if (!allowed.Any(type => MatchesType(instance, type)))
                errors.Add($"{path}: expected one of types [{string.Join(", ", allowed.Select(type => $"'{type}'"))}] but found {Describe(instance)}.");
            return;
        }

        throw new InvalidOperationException($"Schema type at {path} must be a string or an array of strings.");
    }

    private static void ValidateEnum(JsonElement instance, JsonElement enumSchema, string path, List<string> errors)
    {
        if (enumSchema.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException($"Schema enum at {path} must be an array.");

        var instanceNode = JsonNode.Parse(instance.GetRawText());
        foreach (var allowed in enumSchema.EnumerateArray())
        {
            if (JsonNode.DeepEquals(instanceNode, JsonNode.Parse(allowed.GetRawText()))) return;
        }

        errors.Add($"{path}: value is not one of the allowed values.");
    }

    private static void ValidateRequired(JsonElement instance, JsonElement requiredSchema, string path, List<string> errors)
    {
        if (instance.ValueKind != JsonValueKind.Object) return;
        foreach (var required in requiredSchema.EnumerateArray())
        {
            var name = required.GetString()!;
            if (!instance.TryGetProperty(name, out _)) errors.Add($"{path}: missing required property '{name}'.");
        }
    }

    private static void ValidateProperties(JsonElement instance, JsonElement propertiesSchema, string path, List<string> errors)
    {
        if (instance.ValueKind != JsonValueKind.Object) return;
        foreach (var property in propertiesSchema.EnumerateObject())
        {
            if (instance.TryGetProperty(property.Name, out var value))
                ValidateElement(value, property.Value, $"{path}.{property.Name}", errors);
        }
    }

    private static void ValidateAdditionalProperties(JsonElement instance, JsonElement schema, JsonElement additionalProperties, string path, List<string> errors)
    {
        if (instance.ValueKind != JsonValueKind.Object) return;
        var known = schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
            ? properties.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        foreach (var property in instance.EnumerateObject())
        {
            if (known.Contains(property.Name)) continue;
            if (additionalProperties.ValueKind == JsonValueKind.False)
            {
                errors.Add($"{path}: unexpected property '{property.Name}'.");
            }
            else if (additionalProperties.ValueKind == JsonValueKind.Object)
            {
                ValidateElement(property.Value, additionalProperties, $"{path}.{property.Name}", errors);
            }
            else if (additionalProperties.ValueKind != JsonValueKind.True)
            {
                throw new InvalidOperationException($"Schema additionalProperties at {path} must be a boolean or a schema object.");
            }
        }
    }

    private static void ValidateItems(JsonElement instance, JsonElement itemsSchema, string path, List<string> errors)
    {
        if (instance.ValueKind != JsonValueKind.Array) return;
        var index = 0;
        foreach (var item in instance.EnumerateArray())
        {
            ValidateElement(item, itemsSchema, $"{path}[{index}]", errors);
            index++;
        }
    }

    private static bool MatchesType(JsonElement instance, string type) => type switch
    {
        "object" => instance.ValueKind == JsonValueKind.Object,
        "array" => instance.ValueKind == JsonValueKind.Array,
        "string" => instance.ValueKind == JsonValueKind.String,
        "number" => instance.ValueKind == JsonValueKind.Number,
        "integer" => instance.ValueKind == JsonValueKind.Number && instance.TryGetInt64(out _),
        "boolean" => instance.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => instance.ValueKind == JsonValueKind.Null,
        _ => throw new NotSupportedException($"JSON Schema type '{type}' is not supported by the Triagent validator.")
    };

    private static string Describe(JsonElement instance) => instance.ValueKind switch
    {
        JsonValueKind.Object => "object",
        JsonValueKind.Array => "array",
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Null => "null",
        _ => "undefined"
    };
}
