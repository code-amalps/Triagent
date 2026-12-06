using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using TokenGate.Core.Errors;
using TokenGate.Core.Models;
using TokenGate.Core.Providers;
using TokenGate.Core.Routing;

namespace TokenGate.Core.Resilience;

/// <summary>
/// Runs a route's fallback chain with a per-deployment timeout, transient retries with jitter,
/// and a circuit breaker. Fallback happens on 429, 5xx, connection errors and timeouts.
/// </summary>
public sealed class ProviderExecutor : IProviderExecutor
{
    private readonly IProviderRegistry _providers;
    private readonly CircuitBreaker _breaker;
    private readonly IResilienceOptionsProvider _options;
    private readonly ILogger<ProviderExecutor> _logger;

    public ProviderExecutor(
        IProviderRegistry providers,
        CircuitBreaker breaker,
        IResilienceOptionsProvider options,
        ILogger<ProviderExecutor> logger)
    {
        _providers = providers;
        _breaker = breaker;
        _options = options;
        _logger = logger;
    }

    public async Task<ProviderCompletion> CompleteAsync(
        RouteDecision decision,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        var candidates = decision.Chain;
        Exception? last = null;
        string? fallbackFrom = null;

        foreach (var candidate in candidates)
        {
            if (_breaker.IsOpen(candidate.DeploymentName))
            {
                _logger.LogWarning(
                    "Circuit for deployment {Deployment} is open; skipping.",
                    candidate.DeploymentName);
                last = new ProviderException(
                    $"Circuit for '{candidate.DeploymentName}' is open.",
                    503,
                    "circuit_open",
                    transient: true);
                fallbackFrom ??= candidate.DeploymentName;
                continue;
            }

            var (response, error) = await TryCompleteAsync(candidate, request, headers, cancellationToken);
            if (response is not null)
            {
                _breaker.RecordSuccess(candidate.DeploymentName);
                return new ProviderCompletion(response, decision.ServedBy(candidate, fallbackFrom));
            }

            if (error is ProviderException { IsTransient: false } nonTransient)
            {
                throw nonTransient;
            }

            if (error is GatewayException { StatusCode: < 500 } clientError)
            {
                throw clientError;
            }

            _breaker.RecordFailure(candidate.DeploymentName);
            last = error;
            fallbackFrom ??= candidate.DeploymentName;
            _logger.LogWarning(
                error,
                "Deployment {Deployment} failed; trying the next candidate.",
                candidate.DeploymentName);
        }

        throw last switch
        {
            GatewayException gateway => gateway,
            ProviderException provider => provider,
            not null => new ProviderException(
                "No provider could serve the request.",
                502,
                "provider_unavailable",
                transient: true,
                last),
            _ => GatewayException.ProviderUnavailable()
        };
    }

    public async IAsyncEnumerable<ChatCompletionChunk> StreamAsync(
        RouteDecision decision,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers,
        StreamExecutionState state,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var candidates = decision.Chain;
        Exception? last = null;
        string? fallbackFrom = null;

        foreach (var candidate in candidates)
        {
            if (_breaker.IsOpen(candidate.DeploymentName))
            {
                last = new ProviderException(
                    $"Circuit for '{candidate.DeploymentName}' is open.",
                    503,
                    "circuit_open",
                    transient: true);
                fallbackFrom ??= candidate.DeploymentName;
                continue;
            }

            var attempts = Math.Max(0, _options.Current.RetryCount) + 1;
            var yielded = false;

            for (var attempt = 0; attempt < attempts; attempt++)
            {
                if (attempt > 0)
                {
                    await DelayAsync(cancellationToken);
                }

                using var timeout = CreateTimeout(candidate.Deployment.TimeoutSeconds, cancellationToken);
                Exception? failure = null;
                IAsyncEnumerator<ChatCompletionChunk>? enumerator = null;

                try
                {
                    var provider = _providers.Get(candidate.Deployment.Provider);
                    var call = new ProviderCall(request, candidate.Deployment, headers);
                    enumerator = provider
                        .StreamAsync(call, timeout.Token)
                        .GetAsyncEnumerator(timeout.Token);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    failure = MapFailure(candidate.DeploymentName, ex);
                }

                if (failure is null && enumerator is not null)
                {
                    try
                    {
                        while (true)
                        {
                            bool hasNext;
                            try
                            {
                                hasNext = await enumerator.MoveNextAsync();
                            }
                            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                            {
                                failure = MapFailure(candidate.DeploymentName, ex);
                                break;
                            }

                            if (!hasNext)
                            {
                                break;
                            }

                            if (!yielded)
                            {
                                yielded = true;
                                state.ServedDeployment = candidate.DeploymentName;
                                state.FallbackFrom = fallbackFrom;
                                state.RouteReason = decision.Reason;
                                state.Variant = candidate.Variant ?? decision.Variant;
                                state.Decision = decision.ServedBy(candidate, fallbackFrom);
                            }

                            yield return enumerator.Current;
                        }
                    }
                    finally
                    {
                        await enumerator.DisposeAsync();
                    }
                }

                if (failure is null)
                {
                    _breaker.RecordSuccess(candidate.DeploymentName);
                    yield break;
                }

                if (failure is ProviderException { IsTransient: false } providerError)
                {
                    throw providerError;
                }

                if (failure is GatewayException { StatusCode: < 500 } gatewayError)
                {
                    throw gatewayError;
                }

                last = failure;
                if (failure is ProviderException { StatusCode: 429 })
                {
                    break;
                }

                if (yielded)
                {
                    // Headers and bytes are already on the wire; the client must see the error.
                    throw failure;
                }
            }

            _breaker.RecordFailure(candidate.DeploymentName);
            fallbackFrom ??= candidate.DeploymentName;
        }

        throw last switch
        {
            GatewayException gateway => gateway,
            ProviderException provider => provider,
            not null => new ProviderException(
                "No provider could serve the request.",
                502,
                "provider_unavailable",
                transient: true,
                last),
            _ => GatewayException.ProviderUnavailable()
        };
    }

    private async Task<(ChatCompletionResponse? Response, Exception? Error)> TryCompleteAsync(
        RouteCandidate candidate,
        ChatRequest request,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        var attempts = Math.Max(0, _options.Current.RetryCount) + 1;
        Exception? last = null;

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (attempt > 0)
            {
                await DelayAsync(cancellationToken);
            }

            using var timeout = CreateTimeout(candidate.Deployment.TimeoutSeconds, cancellationToken);
            try
            {
                var provider = _providers.Get(candidate.Deployment.Provider);
                var call = new ProviderCall(request, candidate.Deployment, headers);
                var response = await provider.CompleteAsync(call, timeout.Token);
                return (response, null);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                last = new ProviderException(
                    $"Provider '{candidate.DeploymentName}' timed out.",
                    504,
                    "provider_timeout",
                    transient: true);
            }
            catch (ProviderException ex) when (!ex.IsTransient)
            {
                return (null, ex);
            }
            catch (ProviderException ex)
            {
                last = ex;
                if (ex.StatusCode == 429)
                {
                    break;
                }
            }
            catch (GatewayException ex) when (ex.StatusCode < 500)
            {
                return (null, ex);
            }
            catch (GatewayException ex)
            {
                last = ex;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                last = new ProviderException(
                    $"Provider '{candidate.DeploymentName}' failed: {ex.Message}",
                    502,
                    "provider_error",
                    transient: true,
                    ex);
            }
        }

        return (null, last);
    }

    private async Task DelayAsync(CancellationToken cancellationToken)
    {
        var baseDelay = Math.Max(1, _options.Current.RetryBaseDelayMs);
        var maxDelay = Math.Max(baseDelay, _options.Current.RetryMaxDelayMs);
        var delay = Random.Shared.Next(baseDelay, maxDelay + 1);
        await Task.Delay(delay, cancellationToken);
    }

    private static CancellationTokenSource CreateTimeout(int seconds, CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, seconds)));
        return timeout;
    }

    private static Exception MapFailure(string deployment, Exception ex) => ex switch
    {
        ProviderException => ex,
        GatewayException => ex,
        OperationCanceledException => new ProviderException(
            $"Provider '{deployment}' timed out.",
            504,
            "provider_timeout",
            transient: true,
            ex),
        _ => new ProviderException(
            $"Provider '{deployment}' failed: {ex.Message}",
            502,
            "provider_error",
            transient: true,
            ex)
    };
}
