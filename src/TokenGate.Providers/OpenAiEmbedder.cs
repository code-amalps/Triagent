using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;

namespace TokenGate.Providers;

/// <summary>
/// Calls an OpenAI-compatible <c>/v1/embeddings</c> endpoint. Semantic-cache failures are
/// handled by the facade, so this type concentrates on one bounded HTTP call.
/// </summary>
public sealed class OpenAiEmbedder : IEmbedder
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly EmbeddingOptions _options;

    public OpenAiEmbedder(IHttpClientFactory httpClientFactory, EmbeddingOptions options)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
    }

    public string Name => "openai-compatible";

    public int Dimensions => Math.Max(16, _options.Dimensions);

    public async Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new InvalidOperationException("Embedding API key is not configured.");
        }

        var client = _httpClientFactory.CreateClient("embeddings");
        using var request = new HttpRequestMessage(HttpMethod.Post, BuildUrl());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
        request.Content = JsonContent.Create(new
        {
            model = _options.Model,
            input = text
        });

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var payload = await response.Content
            .ReadFromJsonAsync<EmbeddingResponse>(cancellationToken)
            .ConfigureAwait(false);

        var embedding = payload?.Data?.FirstOrDefault()?.Embedding;
        if (embedding is null || embedding.Length == 0)
        {
            throw new InvalidOperationException("Embedding provider returned an empty vector.");
        }

        return embedding;
    }

    private string BuildUrl()
    {
        var baseUrl = (_options.BaseUrl ?? "https://api.openai.com/v1").TrimEnd('/');
        return baseUrl.EndsWith("/embeddings", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : baseUrl + "/embeddings";
    }

    private sealed class EmbeddingResponse
    {
        [JsonPropertyName("data")]
        public List<EmbeddingItem>? Data { get; set; }
    }

    private sealed class EmbeddingItem
    {
        [JsonPropertyName("embedding")]
        public float[]? Embedding { get; set; }
    }
}
