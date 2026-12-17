using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using TokenGate.Core.Configuration;
using TokenGate.Providers;

namespace TokenGate.Providers.Tests;

public sealed class OpenAiEmbedderTests
{
    [Fact]
    public async Task Openai_compatible_embedder_posts_to_embeddings_and_parses_the_vector()
    {
        var handler = new EmbeddingHandler(16);
        var embedder = new OpenAiEmbedder(
            new SingleClientFactory(handler),
            new EmbeddingOptions
            {
                Provider = "OpenAICompat",
                BaseUrl = "https://api.example.test/v1",
                ApiKey = "embed-key",
                Model = "text-embedding-3-small",
                Dimensions = 16
            });

        var vector = await embedder.EmbedAsync("hello world", CancellationToken.None);

        embedder.Name.Should().Be("openai-compatible");
        vector.Should().HaveCount(16);
        handler.RequestUri!.AbsoluteUri.Should().Be("https://api.example.test/v1/embeddings");
        handler.Authorization.Should().Be("Bearer embed-key");
        handler.ApiKey.Should().BeNull();
        handler.Body.Should().Contain("\"input\":\"hello world\"");
        handler.Body.Should().Contain("\"dimensions\":16");
        handler.Body.Should().Contain("\"model\":\"text-embedding-3-small\"");
    }

    [Fact]
    public async Task Azure_embedder_uses_deployment_url_version_and_api_key_header()
    {
        var handler = new EmbeddingHandler(16);
        var embedder = new OpenAiEmbedder(
            new SingleClientFactory(handler),
            new EmbeddingOptions
            {
                Provider = "AzureOpenAI",
                Endpoint = "https://example.openai.azure.com",
                Deployment = "embed-deploy",
                ApiVersion = "2024-10-21",
                ApiKey = "azure-embed-key",
                Model = "text-embedding-3-small",
                Dimensions = 16
            });

        var vector = await embedder.EmbedAsync("hello azure", CancellationToken.None);

        embedder.Name.Should().Be("azure-openai");
        vector.Should().HaveCount(16);
        handler.RequestUri!.AbsoluteUri.Should().Be(
            "https://example.openai.azure.com/openai/deployments/embed-deploy/embeddings?api-version=2024-10-21");
        handler.ApiKey.Should().Be("azure-embed-key");
        handler.Authorization.Should().BeNull();
        handler.Body.Should().Contain("\"input\":\"hello azure\"");
    }

    [Fact]
    public async Task Dimension_mismatch_and_missing_key_fail_with_actionable_errors()
    {
        var mismatch = new OpenAiEmbedder(
            new SingleClientFactory(new EmbeddingHandler(8)),
            new EmbeddingOptions
            {
                Provider = "OpenAICompat",
                BaseUrl = "https://api.example.test/v1",
                ApiKey = "embed-key",
                Dimensions = 16
            });
        var mismatchAct = () => mismatch.EmbedAsync("hello", CancellationToken.None);
        await mismatchAct.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*8 dimensions*Embeddings:Dimensions is 16*");

        var handler = new EmbeddingHandler(16);
        var missingKey = new OpenAiEmbedder(
            new SingleClientFactory(handler),
            new EmbeddingOptions
            {
                Provider = "OpenAICompat",
                BaseUrl = "https://api.example.test/v1",
                Dimensions = 16
            });
        var missingAct = () => missingKey.EmbedAsync("hello", CancellationToken.None);
        await missingAct.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*API key*");
        handler.Requests.Should().Be(0);
    }

    [Theory]
    [InlineData("AzureOpenAI", true)]
    [InlineData("azure", true)]
    [InlineData("OpenAICompat", false)]
    [InlineData("Mock", false)]
    public void Provider_names_are_classified(string provider, bool expected)
    {
        OpenAiEmbedder.IsAzureProvider(provider).Should().Be(expected);
    }

    private sealed class SingleClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public SingleClientFactory(HttpMessageHandler handler)
        {
            _handler = handler;
        }

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class EmbeddingHandler : HttpMessageHandler
    {
        private readonly int _dimensions;

        public EmbeddingHandler(int dimensions)
        {
            _dimensions = dimensions;
        }

        public int Requests { get; private set; }

        public Uri? RequestUri { get; private set; }

        public string? Authorization { get; private set; }

        public string? ApiKey { get; private set; }

        public string Body { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            ApiKey = request.Headers.TryGetValues("api-key", out var values)
                ? values.SingleOrDefault()
                : null;
            Body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);

            var payload = JsonSerializer.Serialize(new
            {
                @object = "list",
                data = new[]
                {
                    new { index = 0, @object = "embedding", embedding = Enumerable.Repeat(0.5f, _dimensions).ToArray() }
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        }
    }
}
