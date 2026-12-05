using Microsoft.Extensions.Options;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;
using TokenGate.Core.Providers;

namespace TokenGate.Providers;

/// <summary>Provider for Azure OpenAI deployments.</summary>
public sealed class AzureOpenAiProvider : IProvider
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AzureOpenAiOptions _options;

    public AzureOpenAiProvider(IHttpClientFactory httpClientFactory, IOptions<AzureOpenAiOptions> options)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
    }

    public string ProviderType => "azure-openai";

    public async Task<ChatCompletionResponse> CompleteAsync(ProviderCall call, CancellationToken cancellationToken)
    {
        using var message = CreateMessage(call, stream: false);
        return await ProviderHttp.SendAsync(_httpClientFactory.CreateClient("providers"), message, cancellationToken);
    }

    public IAsyncEnumerable<ChatCompletionChunk> StreamAsync(ProviderCall call, CancellationToken cancellationToken)
    {
        var message = CreateMessage(call, stream: true);
        return ProviderHttp.StreamAsync(_httpClientFactory.CreateClient("providers"), message, cancellationToken);
    }

    private HttpRequestMessage CreateMessage(ProviderCall call, bool stream)
    {
        var endpoint = call.Deployment.BaseUrl ?? _options.Endpoint;
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            throw new ProviderException("Azure OpenAI endpoint is not configured.", 500, "provider_not_configured");
        }

        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new ProviderException("Azure OpenAI API key is not configured.", 500, "provider_not_configured");
        }

        var deployment = call.Deployment.Deployment ?? call.Deployment.Model ?? call.Request.Model;
        var apiVersion = call.Deployment.ApiVersion ?? _options.ApiVersion;
        var url = $"{endpoint.TrimEnd('/')}/openai/deployments/{Uri.EscapeDataString(deployment)}/chat/completions?api-version={Uri.EscapeDataString(apiVersion)}";

        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = ProviderHttp.CreateJsonBody(ProviderHttp.BuildBody(call.Request, call.Deployment, stream))
        };
        request.Headers.Add("api-key", _options.ApiKey);
        return request;
    }
}
