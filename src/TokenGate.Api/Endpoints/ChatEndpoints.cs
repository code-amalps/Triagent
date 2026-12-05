using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TokenGate.Api.Middleware;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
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
        IOptions<MockProviderOptions> mockOptions,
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

        context.Response.Headers[TokenGateHeaders.RequestId] = requestId;
        context.Response.Headers[TokenGateHeaders.Cache] = "BYPASS";
        context.Response.Headers[TokenGateHeaders.ModelUsed] = decision.DeploymentName;
        context.Response.Headers[TokenGateHeaders.RouteReason] = decision.Reason;
        context.Response.Headers[TokenGateHeaders.TokensSaved] = "0";
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[TokenGateHeaders.LatencyMs] =
                stopwatch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture);
            return Task.CompletedTask;
        });

        if (request.Stream)
        {
            await HandleStreamingAsync(context, request, call, provider, pricing, mockOptions.Value, decision, requestId, logger);
            return;
        }

        var response = await provider.CompleteAsync(call, context.RequestAborted);
        response.Usage ??= EstimateUsage(request, response, mockOptions.Value.TokenPerWord);

        var cost = pricing.CalculateCost(decision.Deployment, response.Usage);
        context.Response.Headers[TokenGateHeaders.CostUsd] = FormatCost(cost);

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
        MockProviderOptions mockOptions,
        RouteDecision decision,
        string requestId,
        ILogger logger)
    {
        var estimatedUsage = new Usage
        {
            PromptTokens = TokenEstimator.EstimatePrompt(request, mockOptions.TokenPerWord),
            CompletionTokens = request.MaxTokens ?? request.MaxCompletionTokens ?? 256
        };
        estimatedUsage.TotalTokens = estimatedUsage.PromptTokens + estimatedUsage.CompletionTokens;
        context.Response.Headers[TokenGateHeaders.CostUsd] =
            FormatCost(pricing.CalculateCost(decision.Deployment, estimatedUsage));

        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        try
        {
            await context.Response.StartAsync(context.RequestAborted);

            Usage? usage = null;
            await foreach (var chunk in provider.StreamAsync(call, context.RequestAborted))
            {
                if (chunk.Usage is not null)
                {
                    usage = chunk.Usage;
                }

                await WriteSseAsync(context, chunk, context.RequestAborted);
            }

            if (usage is not null)
            {
                logger.LogInformation(
                    "chat.stream tenant request={RequestId} deployment={Deployment} promptTokens={PromptTokens} completionTokens={CompletionTokens}",
                    requestId,
                    decision.DeploymentName,
                    usage.PromptTokens,
                    usage.CompletionTokens);
            }

            await context.Response.WriteAsync("data: [DONE]\n\n", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Client disconnected.
        }
        catch (Exception ex) when (ex is ProviderException or GatewayException)
        {
            logger.LogWarning(ex, "Streaming failed after headers were sent for request {RequestId}.", requestId);
            var envelope = ex is GatewayException gateway
                ? gateway.ToEnvelope()
                : OpenAiErrorEnvelope.Create(ex.Message, "server_error", "provider_error");
            var payload = JsonSerializer.Serialize(envelope, JsonDefaults.Api);
            await context.Response.WriteAsync($"data: {payload}\n\n", CancellationToken.None);
            await context.Response.WriteAsync("data: [DONE]\n\n", CancellationToken.None);
            await context.Response.Body.FlushAsync(CancellationToken.None);
        }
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
}
