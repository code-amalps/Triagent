using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TokenGate.Api.Middleware;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Metering;
using TokenGate.Core.Models;
using TokenGate.Core.Pricing;
using TokenGate.Core.Providers;
using TokenGate.Core.Routing;
using TokenGate.Core.Tokens;
using TokenGate.Providers.Mock;

namespace TokenGate.Api.Endpoints;

/// <summary>OpenAI-compatible chat completion endpoints.</summary>
public static class ChatEndpoints
{
    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/chat/completions", HandleChatCompletionsAsync);
        return app;
    }

    private static async Task HandleChatCompletionsAsync(
        HttpContext context,
        ChatRequest request,
        IDeploymentResolver resolver,
        IProviderRegistry providers,
        IPricingService pricing,
        IPricingCatalog pricingCatalog,
        IRequestRecordWriter records,
        IOptions<MockProviderOptions> mockOptions,
        IOptions<AuthOptions> authOptions,
        ILoggerFactory loggerFactory)
    {
        var principal = context.Items[GatewayAuthenticationMiddleware.PrincipalItemKey] as GatewayPrincipal
            ?? throw GatewayException.Unauthorized();

        ValidateRequest(request);

        var headers = CollectGatewayHeaders(context);
        var policyOverride = headers.GetValueOrDefault(TokenGateHeaders.RoutePolicy);
        var decision = resolver.Resolve(request, policyOverride, headers);
        var call = new ProviderCall(request, decision.Deployment, headers);
        var provider = providers.Get(decision.Deployment.Provider);

        var requestId = Ulid.NewUlid();
        var stopwatch = Stopwatch.StartNew();
        var logger = loggerFactory.CreateLogger("TokenGate.Chat");
        var startedAt = DateTimeOffset.UtcNow;
        var clientWantsUsage = request.StreamOptions?.IncludeUsage == true;

        if (request.Stream && !clientWantsUsage)
        {
            // Ask upstream for usage even when the client did not; the gateway needs it for
            // accurate metering and will hide it from the client below.
            request.StreamOptions = new StreamOptions { IncludeUsage = true };
        }

        context.Response.Headers[TokenGateHeaders.RequestId] = requestId;
        context.Response.Headers[TokenGateHeaders.Cache] = CacheStatuses.Bypass;
        context.Response.Headers[TokenGateHeaders.ModelUsed] = decision.DeploymentName;
        context.Response.Headers[TokenGateHeaders.RouteReason] = decision.Reason;
        context.Response.Headers[TokenGateHeaders.TokensSaved] = "0";
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[TokenGateHeaders.LatencyMs] =
                stopwatch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture);
            return Task.CompletedTask;
        });

        var recordContext = new RecordContext(
            requestId,
            principal,
            request,
            decision,
            headers,
            startedAt,
            authOptions.Value);

        if (request.Stream)
        {
            await HandleStreamingAsync(
                context,
                request,
                call,
                provider,
                pricing,
                pricingCatalog,
                records,
                mockOptions.Value,
                decision,
                recordContext,
                clientWantsUsage,
                stopwatch,
                logger);
            return;
        }

        ChatCompletionResponse response;
        try
        {
            response = await provider.CompleteAsync(call, context.RequestAborted);
        }
        catch (ProviderException ex)
        {
            records.TryEnqueue(recordContext.CreateError(ex.StatusCode, ex.Code, stopwatch.ElapsedMilliseconds));
            throw;
        }

        var estimated = false;
        if (response.Usage is null)
        {
            response.Usage = EstimateUsage(request, response, mockOptions.Value.TokenPerWord);
            estimated = true;
        }

        var cost = await CalculateCostAsync(pricing, pricingCatalog, decision, response.Usage, context.RequestAborted);
        context.Response.Headers[TokenGateHeaders.CostUsd] = FormatCost(cost);

        records.TryEnqueue(recordContext.CreateSuccess(
            usage: response.Usage,
            estimated: estimated,
            costUsd: cost,
            streamed: false,
            latencyMs: stopwatch.ElapsedMilliseconds,
            ttfbMs: null,
            finishReason: response.Choices.FirstOrDefault()?.FinishReason));

        logger.LogInformation(
            "chat.completion tenant={TenantId} request={RequestId} deployment={Deployment} route={Route} promptTokens={PromptTokens} completionTokens={CompletionTokens} costUsd={CostUsd} latencyMs={LatencyMs}",
            principal.TenantId,
            requestId,
            decision.DeploymentName,
            decision.Reason,
            response.Usage.PromptTokens,
            response.Usage.CompletionTokens,
            cost,
            stopwatch.ElapsedMilliseconds);

        await context.Response.WriteAsJsonAsync(response, JsonDefaults.Api, context.RequestAborted);
    }

    private static async Task HandleStreamingAsync(
        HttpContext context,
        ChatRequest request,
        ProviderCall call,
        IProvider provider,
        IPricingService pricing,
        IPricingCatalog pricingCatalog,
        IRequestRecordWriter records,
        MockProviderOptions mockOptions,
        RouteDecision decision,
        RecordContext recordContext,
        bool clientWantsUsage,
        Stopwatch stopwatch,
        ILogger logger)
    {
        var estimatedUsage = new Usage
        {
            PromptTokens = TokenEstimator.EstimatePrompt(request, mockOptions.TokenPerWord),
            CompletionTokens = request.MaxTokens ?? request.MaxCompletionTokens ?? 256
        };
        estimatedUsage.TotalTokens = estimatedUsage.PromptTokens + estimatedUsage.CompletionTokens;
        var estimatedCost = await CalculateCostAsync(
            pricing,
            pricingCatalog,
            decision,
            estimatedUsage,
            context.RequestAborted);
        context.Response.Headers[TokenGateHeaders.CostUsd] = FormatCost(estimatedCost);

        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        Usage? usage = null;
        int? ttfbMs = null;
        string? finishReason = null;
        var content = new StringBuilder();

        try
        {
            await context.Response.StartAsync(context.RequestAborted);

            await foreach (var chunk in provider.StreamAsync(call, context.RequestAborted))
            {
                ttfbMs ??= (int)stopwatch.ElapsedMilliseconds;

                if (chunk.Usage is not null)
                {
                    usage = chunk.Usage;
                    if (!clientWantsUsage)
                    {
                        chunk.Usage = null;
                    }
                }

                foreach (var choice in chunk.Choices)
                {
                    if (choice.Delta.Content is { Length: > 0 } delta)
                    {
                        content.Append(delta);
                    }

                    if (choice.FinishReason is not null)
                    {
                        finishReason = choice.FinishReason;
                    }
                }

                await WriteSseAsync(context, chunk, context.RequestAborted);
            }

            var estimated = usage is null;
            usage ??= new Usage
            {
                PromptTokens = TokenEstimator.EstimatePrompt(request, mockOptions.TokenPerWord),
                CompletionTokens = TokenEstimator.Estimate(content.ToString(), mockOptions.TokenPerWord)
            };
            usage.TotalTokens = usage.PromptTokens + usage.CompletionTokens;

            var cost = await CalculateCostAsync(pricing, pricingCatalog, decision, usage, context.RequestAborted);
            records.TryEnqueue(recordContext.CreateSuccess(
                usage,
                estimated,
                cost,
                streamed: true,
                latencyMs: stopwatch.ElapsedMilliseconds,
                ttfbMs: ttfbMs,
                finishReason: finishReason));

            logger.LogInformation(
                "chat.stream tenant={TenantId} request={RequestId} deployment={Deployment} promptTokens={PromptTokens} completionTokens={CompletionTokens} costUsd={CostUsd} estimated={Estimated}",
                recordContext.Principal.TenantId,
                recordContext.RequestId,
                decision.DeploymentName,
                usage.PromptTokens,
                usage.CompletionTokens,
                cost,
                estimated);

            await context.Response.WriteAsync("data: [DONE]\n\n", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            records.TryEnqueue(recordContext.CreateError(499, "client_disconnected", stopwatch.ElapsedMilliseconds, usage));
        }
        catch (Exception ex) when (ex is ProviderException or GatewayException)
        {
            var status = ex is GatewayException gateway ? gateway.StatusCode : ((ProviderException)ex).StatusCode;
            var code = ex is GatewayException g ? g.Code : ((ProviderException)ex).Code;
            records.TryEnqueue(recordContext.CreateError(status, code, stopwatch.ElapsedMilliseconds, usage));

            logger.LogWarning(ex, "Streaming failed after headers were sent for request {RequestId}.", recordContext.RequestId);
            var envelope = ex is GatewayException gatewayException
                ? gatewayException.ToEnvelope()
                : OpenAiErrorEnvelope.Create(ex.Message, "server_error", "provider_error");
            var payload = JsonSerializer.Serialize(envelope, JsonDefaults.Api);
            await context.Response.WriteAsync($"data: {payload}\n\n", CancellationToken.None);
            await context.Response.WriteAsync("data: [DONE]\n\n", CancellationToken.None);
            await context.Response.Body.FlushAsync(CancellationToken.None);
        }
    }

    private static async Task<decimal> CalculateCostAsync(
        IPricingService pricing,
        IPricingCatalog pricingCatalog,
        RouteDecision decision,
        Usage usage,
        CancellationToken cancellationToken)
    {
        PriceQuote? quote = null;
        try
        {
            quote = await pricingCatalog.GetPriceAsync(decision.DeploymentName, DateTimeOffset.UtcNow, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Catalog implementations fail open; this guard keeps any unexpected error from
            // affecting the request path.
        }

        return quote is null
            ? pricing.CalculateCost(decision.Deployment, usage)
            : PricingMath.CalculateCost(quote, usage);
    }

    private static async Task WriteSseAsync(HttpContext context, ChatCompletionChunk chunk, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(chunk, JsonDefaults.Api);
        await context.Response.WriteAsync($"data: {payload}\n\n", cancellationToken);
        await context.Response.Body.FlushAsync(cancellationToken);
    }

    private static void ValidateRequest(ChatRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Model))
        {
            throw GatewayException.InvalidRequest("The 'model' field is required.", "model", "model_required");
        }

        if (request.Messages.Count == 0)
        {
            throw GatewayException.InvalidRequest("The 'messages' field must contain at least one message.", "messages", "messages_required");
        }

        if (request.N is > 1)
        {
            throw GatewayException.InvalidRequest(
                "The 'n' parameter greater than 1 is not supported by this gateway yet.",
                "n",
                "unsupported_parameter");
        }
    }

    private static Usage EstimateUsage(ChatRequest request, ChatCompletionResponse response, double tokensPerWord)
    {
        var prompt = TokenEstimator.EstimatePrompt(request, tokensPerWord);
        var completion = response.Choices.Count > 0
            ? TokenEstimator.Estimate(response.Choices[0].Message.GetText(), tokensPerWord)
            : 0;

        return new Usage
        {
            PromptTokens = prompt,
            CompletionTokens = completion,
            TotalTokens = prompt + completion
        };
    }

    private static Dictionary<string, string> CollectGatewayHeaders(HttpContext context)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in context.Request.Headers)
        {
            if (header.Key.StartsWith(ProductInfo.HeaderPrefix, StringComparison.OrdinalIgnoreCase) &&
                header.Value.Count > 0)
            {
                headers[header.Key.ToLowerInvariant()] = header.Value.ToString();
            }
        }

        return headers;
    }

    private static string FormatCost(decimal cost) =>
        cost.ToString("0.00000000", CultureInfo.InvariantCulture);

    private sealed record RecordContext(
        string RequestId,
        GatewayPrincipal Principal,
        ChatRequest Request,
        RouteDecision Decision,
        IReadOnlyDictionary<string, string> Headers,
        DateTimeOffset StartedAt,
        AuthOptions Auth)
    {
        public RequestRecord CreateSuccess(
            Usage usage,
            bool estimated,
            decimal costUsd,
            bool streamed,
            long latencyMs,
            int? ttfbMs,
            string? finishReason)
        {
            var record = CreateBase(200, null, latencyMs, usage, streamed, ttfbMs);
            record.TokensEstimated = estimated;
            record.CostUsd = costUsd;
            record.FinishReason = finishReason;
            return record;
        }

        public RequestRecord CreateError(int statusCode, string? errorCode, long latencyMs, Usage? usage = null) =>
            CreateBase(statusCode, errorCode, latencyMs, usage, streamed: Request.Stream, ttfbMs: null);

        private RequestRecord CreateBase(
            int statusCode,
            string? errorCode,
            long latencyMs,
            Usage? usage,
            bool streamed,
            int? ttfbMs)
        {
            var app = GetHeader(TokenGateHeaders.App) ?? Principal.DefaultApp;
            var user = GetHeader(TokenGateHeaders.User);

            return new RequestRecord
            {
                Id = RequestId,
                TenantId = Principal.TenantId,
                TeamId = Principal.TeamId,
                KeyId = Principal.KeyId,
                App = app,
                Feature = GetHeader(TokenGateHeaders.Feature),
                UserHash = HashUser(user),
                Tags = GetHeader(TokenGateHeaders.Tags),
                ExperimentId = GetHeader(TokenGateHeaders.Experiment),
                RequestedModel = Request.Model,
                ServedDeployment = Decision.DeploymentName,
                RouteReason = Decision.Reason,
                FallbackFrom = Decision.FallbackFrom,
                CacheStatus = CacheStatuses.Bypass,
                Streamed = streamed,
                PromptTokens = usage?.PromptTokens ?? 0,
                CompletionTokens = usage?.CompletionTokens ?? 0,
                CachedPromptTokens = usage?.PromptTokensDetails?.CachedTokens ?? 0,
                TokensEstimated = usage is null,
                CostUsd = 0m,
                CostAvoidedUsd = 0m,
                LatencyMs = (int)Math.Min(int.MaxValue, latencyMs),
                TtfbMs = ttfbMs,
                StatusCode = statusCode,
                ErrorCode = errorCode,
                CreatedAt = StartedAt
            };
        }

        private string? GetHeader(string name) =>
            Headers.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

        private string? HashUser(string? user)
        {
            if (string.IsNullOrWhiteSpace(user))
            {
                return null;
            }

            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(Auth.UserHashSecret + user));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }
    }
}
