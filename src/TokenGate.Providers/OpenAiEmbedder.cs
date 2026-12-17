using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;

namespace TokenGate.Providers;

/// <summary>
/// Calls an OpenAI-compatible or Azure OpenAI embeddings endpoint. Semantic-cache failures are
/// handled by the facade, so this type concentrates on one bounded HTTP call.
/// </summary>
public sealed class OpenAiEmbedder : IEmbedder
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly EmbeddingOptions _options;
    private readonly bool _azure;

    public OpenAiEmbedder(IHttpClientFactory httpClientFactory, EmbeddingOptions options)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _azure = IsAzureProvider(options.Provider);
    }

    public string Name => _azure ? "azure-openai" : "openai-compatible";

    public int Dimensions => Math.Max(16, _options.Dimensions);

    /// <summary>Returns true when the provider name selects Azure OpenAI.</summary>
    public static bool IsAzureProvider(string? provider) =>
        string.Equals(provider, "AzureOpenAI", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(provider, "Azure", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(provider, "azure-openai", StringComparison.OrdinalIgnoreCase);

    public async Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new InvalidOperationException("Embedding API key is not configured.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(100, _options.TimeoutMs)));

        using var request = CreateRequest(text, _options.ApiKey);
        var client = _httpClientFactory.CreateClient("embeddings");
        using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var payload = await response.Content
            .ReadFromJsonAsync<EmbeddingResponse>(timeout.Token)
            .ConfigureAwait(false);

        var embedding = payload?.Data?.FirstOrDefault()?.Embedding;
        if (embedding is null || embedding.Length == 0)
        {
            throw new InvalidOperationException("Embedding provider returned an empty vector.");
        }

        if (embedding.Length != Dimensions)
        {
            throw new InvalidOperationException(
                $"Embedding provider returned {embedding.Length} dimensions but Embeddings:Dimensions is {Dimensions}. " +
                "Set Embeddings:Dimensions to match the model.");
        }

        return embedding;
    }

    private HttpRequestMessage CreateRequest(string text, string apiKey)
    {
        if (_azure)
        {
            var endpoint = (_options.Endpoint ?? _options.BaseUrl ?? string.Empty).TrimEnd('/');
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                throw new InvalidOperationException("Azure OpenAI embedding endpoint is not configured.");
            }

            var deployment = string.IsNullOrWhiteSpace(_options.Deployment) ? _options.Model : _options.Deployment;
            if (string.IsNullOrWhiteSpace(deployment))
            {
                throw new InvalidOperationException("Azure OpenAI embedding deployment is not configured.");
            }

            var apiVersion = string.IsNullOrWhiteSpace(_options.ApiVersion) ? "2024-10-21" : _options.ApiVersion;
            var url = $"{endpoint}/openai/deployments/{Uri.EscapeDataString(deployment)}/embeddings" +
                      $"?api-version={Uri.EscapeDataString(apiVersion)}";
            var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(CreateBody(text))
            };
            request.Headers.Add("api-key", apiKey);
            return request;
        }

        var baseUrl = string.IsNullOrWhiteSpace(_options.BaseUrl)
            ? "https://api.openai.com/v1"
            : _options.BaseUrl.TrimEnd('/');
        var openAiUrl = baseUrl.EndsWith("/embeddings", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : baseUrl + "/embeddings";
        var compatibleRequest = new HttpRequestMessage(HttpMethod.Post, openAiUrl)
        {
            Content = JsonContent.Create(CreateBody(text))
        };
        compatibleRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return compatibleRequest;
    }

    private object CreateBody(string text) => new
    {
        model = _options.Model,
        input = text,
        dimensions = Dimensions
    };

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
