using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Triagent.Application.Llm;

namespace Triagent.Infrastructure.Llm;

public sealed class OpenAiCompatibleLlmClient(HttpClient httpClient, LlmOptions options, TimeProvider timeProvider, ILogger? logger = null)
    : OpenAiChatClientBase(httpClient, options, timeProvider, logger)
{
    public override string Provider => LlmProviders.OpenAiCompatible;

    protected override Uri BuildEndpoint()
    {
        if (string.IsNullOrWhiteSpace(Options.BaseUrl))
            throw new InvalidOperationException("Llm:BaseUrl is required for the OpenAiCompatible provider.");
        return new Uri($"{Options.BaseUrl.TrimEnd('/')}/chat/completions", UriKind.Absolute);
    }

    protected override Task ApplyAuthenticationAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(Options.ApiKey))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Options.ApiKey);
        return Task.CompletedTask;
    }
}
