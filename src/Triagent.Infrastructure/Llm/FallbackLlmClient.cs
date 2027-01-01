using Microsoft.Extensions.Logging;
using Triagent.Application.Llm;

namespace Triagent.Infrastructure.Llm;

/// <summary>
/// Optional LLM fallback wrapper configured with Llm__FallbackProvider (off by default).
/// Transient primary-provider failures (unavailable or timed out) are retried once against the
/// configured fallback provider; non-transient errors and invalid structured output are not masked.
/// </summary>
public sealed class FallbackLlmClient(ILlmClient primary, ILlmClient fallback, ILogger? logger = null) : ILlmClient
{
    public string Provider => primary.Provider;

    public async Task<LlmCompletion> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return await primary.CompleteAsync(request, cancellationToken);
        }
        catch (LlmProviderException exception) when (IsTransient(exception) && !cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning(
                "Primary LLM provider {PrimaryProvider} failed with {ErrorCode}; trying fallback provider {FallbackProvider}.",
                primary.Provider, exception.ErrorCode, fallback.Provider);
            try
            {
                var completion = await fallback.CompleteAsync(request, cancellationToken);
                return completion with { Provider = fallback.Provider };
            }
            catch (LlmProviderException fallbackException)
            {
                logger?.LogWarning(
                    "Fallback LLM provider {FallbackProvider} failed with {ErrorCode} after primary provider {PrimaryProvider} failed with {PrimaryErrorCode}.",
                    fallback.Provider, fallbackException.ErrorCode, primary.Provider, exception.ErrorCode);
                throw new LlmProviderException(
                    IsTransient(fallbackException) ? LlmFailureCodes.ProviderUnavailable : fallbackException.ErrorCode,
                    $"Primary LLM provider '{primary.Provider}' failed ({exception.ErrorCode}) and fallback provider '{fallback.Provider}' failed ({fallbackException.ErrorCode}).",
                    fallbackException);
            }
        }
    }

    private static bool IsTransient(LlmProviderException exception) =>
        exception.ErrorCode is LlmFailureCodes.ProviderUnavailable or LlmFailureCodes.ProviderTimeout;
}
