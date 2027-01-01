using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Triagent.Application.Llm;

namespace Triagent.Infrastructure.Llm;

public interface IAzureAccessTokenProvider
{
    ValueTask<string> GetTokenAsync(CancellationToken cancellationToken = default);
}

public sealed class AzureOpenAiLlmClient(
    HttpClient httpClient,
    LlmOptions options,
    TimeProvider timeProvider,
    IAzureAccessTokenProvider? tokenProvider = null,
    ILogger? logger = null)
    : OpenAiChatClientBase(httpClient, options, timeProvider, logger)
{
    public override string Provider => LlmProviders.AzureOpenAi;

    protected override string RequestedModel(LlmRequest request) =>
        !string.IsNullOrWhiteSpace(Options.Deployment) ? Options.Deployment : base.RequestedModel(request);

    protected override Uri BuildEndpoint()
    {
        if (string.IsNullOrWhiteSpace(Options.Endpoint))
            throw new InvalidOperationException("Llm:Endpoint is required for the AzureOpenAi provider.");
        if (string.IsNullOrWhiteSpace(Options.Deployment))
            throw new InvalidOperationException("Llm:Deployment is required for the AzureOpenAi provider.");
        if (string.IsNullOrWhiteSpace(Options.ApiVersion))
            throw new InvalidOperationException("Llm:ApiVersion is required for the AzureOpenAi provider.");

        var deployment = Uri.EscapeDataString(Options.Deployment);
        var apiVersion = Uri.EscapeDataString(Options.ApiVersion);
        return new Uri($"{Options.Endpoint.TrimEnd('/')}/openai/deployments/{deployment}/chat/completions?api-version={apiVersion}", UriKind.Absolute);
    }

    protected override async Task ApplyAuthenticationAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(Options.ApiKey))
        {
            message.Headers.TryAddWithoutValidation("api-key", Options.ApiKey);
            return;
        }

        if (!Options.UseEntraAuth)
            throw new LlmProviderException(LlmFailureCodes.ProviderError, "AzureOpenAi requires Llm:ApiKey or Llm:UseEntraAuth=true.");
        if (tokenProvider is null)
            throw new LlmProviderException(LlmFailureCodes.ProviderError, "AzureOpenAi Entra auth requires an IAzureAccessTokenProvider registration.");

        var token = await tokenProvider.GetTokenAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(token))
            throw new LlmProviderException(LlmFailureCodes.ProviderError, "AzureOpenAi token provider returned an empty token.");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }
}
