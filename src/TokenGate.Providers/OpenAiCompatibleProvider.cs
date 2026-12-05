using System.Net.Http.Headers;
using Microsoft.Extensions.Options;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;
using TokenGate.Core.Providers;

namespace TokenGate.Providers;

/// <summary>Provider for any endpoint that implements the OpenAI chat completions API.</summary>
public sealed class OpenAiCompatibleProvider : IProvider
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly OpenAiCompatibleOptions _options;

    public OpenAiCompatibleProvider(IHttpClientFactory httpClientFactory, IOptions<OpenAiCompatibleOptions> options)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
    }

    public string ProviderType => "openai-compatible";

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
        var baseUrl = call.Deployment.BaseUrl ?? _options.BaseUrl;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ProviderException("OpenAI-compatible provider base URL is not configured.", 500, "provider_not_configured");
        }

        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            throw new ProviderException("OpenAI-compatible provider API key is not configured.", 500, "provider_not_configured");
        }

        var url = new Uri(new Uri(baseUrl.TrimEnd('/') + "/"), "chat/completions");
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = ProviderHttp.CreateJsonBody(ProviderHttp.BuildBody(call.Request, call.Deployment, stream))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
        return request;
    }
}
