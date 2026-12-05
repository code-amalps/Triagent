using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;

namespace TokenGate.Providers;

/// <summary>Configuration for an OpenAI-compatible endpoint.</summary>
public sealed class OpenAiCompatibleOptions
{
    public string? BaseUrl { get; set; }

    public string? ApiKey { get; set; }
}

/// <summary>Configuration for Azure OpenAI.</summary>
public sealed class AzureOpenAiOptions
{
    public string? Endpoint { get; set; }

    public string? ApiKey { get; set; }

    public string ApiVersion { get; set; } = "2024-10-21";
}

/// <summary>Shared HTTP and SSE handling for OpenAI-shaped providers.</summary>
internal static class ProviderHttp
{
    public static readonly MediaTypeHeaderValue JsonContentType = new("application/json");

    public static StringContent CreateJsonBody(JsonObject body) =>
        new(body.ToJsonString(JsonDefaults.Api), Encoding.UTF8, JsonContentType);

    public static JsonObject BuildBody(ChatRequest request, DeploymentConfig deployment, bool stream)
    {
        var node = JsonSerializer.SerializeToNode(request, JsonDefaults.Api) as JsonObject
            ?? throw new InvalidOperationException("Chat request did not serialize to a JSON object.");

        node["model"] = deployment.Model ?? deployment.Deployment ?? request.Model;
        node["stream"] = stream;
        if (stream)
        {
            node["stream_options"] = new JsonObject { ["include_usage"] = true };
        }

        return node;
    }

    public static async Task<ChatCompletionResponse> SendAsync(
        HttpClient client,
        HttpRequestMessage message,
        CancellationToken cancellationToken)
    {
        using var response = await client.SendAsync(message, cancellationToken);
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw CreateProviderException(response.StatusCode, payload);
        }

        var parsed = JsonSerializer.Deserialize<ChatCompletionResponse>(payload, JsonDefaults.Api)
            ?? throw new ProviderException("Provider returned an empty response.", 502, "invalid_provider_response");

        return parsed;
    }

    public static async IAsyncEnumerable<ChatCompletionChunk> StreamAsync(
        HttpClient client,
        HttpRequestMessage message,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var payload = await response.Content.ReadAsStringAsync(cancellationToken);
            throw CreateProviderException(response.StatusCode, payload);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var data = line[5..].Trim();
            if (data.Length == 0)
            {
                continue;
            }

            if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                yield break;
            }

            ChatCompletionChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<ChatCompletionChunk>(data, JsonDefaults.Api);
            }
            catch (JsonException ex)
            {
                throw new ProviderException("Provider returned a malformed streaming chunk.", 502, "invalid_provider_response", inner: ex);
            }

            if (chunk is not null)
            {
                yield return chunk;
            }
        }
    }

    private static ProviderException CreateProviderException(System.Net.HttpStatusCode statusCode, string payload)
    {
        var message = $"Provider returned HTTP {(int)statusCode}.";
        string? code = null;

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.TryGetProperty("error", out var error))
            {
                if (error.TryGetProperty("message", out var errorMessage) && errorMessage.ValueKind == JsonValueKind.String)
                {
                    message = errorMessage.GetString() ?? message;
                }

                if (error.TryGetProperty("code", out var errorCode) && errorCode.ValueKind == JsonValueKind.String)
                {
                    code = errorCode.GetString();
                }
            }
        }
        catch (JsonException)
        {
            // Keep the status-only message; never echo arbitrary upstream bodies.
        }

        return new ProviderException(message, (int)statusCode, code);
    }
}
