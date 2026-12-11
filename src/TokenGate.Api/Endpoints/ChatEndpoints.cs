using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TokenGate.Api.Logging;
using TokenGate.Api.Middleware;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Core.Budgets;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Metering;
using TokenGate.Core.Models;
using TokenGate.Core.Pricing;
using TokenGate.Core.Resilience;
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
        IProviderExecutor executor,
        IPricingService pricing,
        IPricingCatalog pricingCatalog,
        IRequestRecordWriter records,
        IChatCache cache,
        ISemanticCache semanticCache,
        PromptTrimmer trimmer,
        BudgetService budgets,
        IOptions<MockProviderOptions> mockOptions,
        IOptions<AuthOptions> authOptions,
        PayloadLogger payloadLogger,
        ILoggerFactory loggerFactory)
    {
        var principal = context.Items[GatewayAuthenticationMiddleware.PrincipalItemKey] as GatewayPrincipal
            ?? throw GatewayException.Unauthorized();

        ValidateRequest(request);

        var headers = CollectGatewayHeaders(context);
        var policyOverride = headers.GetValueOrDefault(TokenGateHeaders.RoutePolicy);
        var decision = resolver.Resolve(request, policyOverride, headers);
        var trimResult = trimmer.Trim(request, decision.DeploymentName);
        request = trimResult.Request;
        if (trimResult.Changed)
        {
            var rerouted = resolver.Resolve(request, policyOverride, headers);
            if (rerouted.DeploymentName != decision.DeploymentName)
            {
                trimmer.ApplyMaxTokensCap(request, rerouted.DeploymentName);
                decision = rerouted;
            }
        }

        var app = headers.GetValueOrDefault(TokenGateHeaders.App) ?? principal.DefaultApp;

        var requestId = Ulid.NewUlid();
        var stopwatch = Stopwatch.StartNew();
        var logger = loggerFactory.CreateLogger("TokenGate.Chat");
        var startedAt = DateTimeOffset.UtcNow;
        var clientWantsUsage = request.StreamOptions?.IncludeUsage == true;

        var cacheDirective = headers.GetValueOrDefault(TokenGateHeaders.Cache);
        var cacheEligible = cache.IsEligible(request, cacheDirective);
        var semanticEligible = semanticCache.IsEligible(request, cacheDirective);
        var cacheKey = cacheEligible
            ? cache.BuildKey(principal.TenantId, decision.DeploymentName, request)
            : null;
        var refreshCache = cacheEligible && CacheEligibility.IsRefresh(cacheDirective);

        if (!cacheEligible)
        {
            cache.RecordBypass();
        }

        if (cacheEligible && !semanticEligible)
        {
            semanticCache.RecordBypass();
        }

        if (request.Stream && !clientWantsUsage)
        {
            // Ask upstream for usage even when the client did not; the gateway needs it for
            // accurate metering and will hide it from the client below.
            request.StreamOptions = new StreamOptions { IncludeUsage = true };
        }

        context.Response.Headers[TokenGateHeaders.RequestId] = requestId;
        context.Response.Headers[TokenGateHeaders.Cache] =
            cacheEligible ? CacheStatuses.Miss : CacheStatuses.Bypass;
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
                executor,
                pricing,
                pricingCatalog,
                records,
                cache,
                semanticCache,
                budgets,
                cacheKey,
                cacheEligible,
                semanticEligible,
                refreshCache,
                mockOptions.Value,
                payloadLogger,
                decision,
                recordContext,
                clientWantsUsage,
                stopwatch,
                logger);
            return;
        }

        if (cacheKey is not null && !refreshCache)
        {
            var entry = await cache.GetAsync(cacheKey, context.RequestAborted);
            if (entry is not null)
            {
                await WriteCacheHitAsync(
                    context,
                    entry,
                    records,
                    recordContext,
                    payloadLogger,
                    stopwatch,
                    logger,
                    CacheStatuses.HitExact,
                    similarity: null);
                return;
            }

            if (semanticEligible)
            {
                var semanticHit = await semanticCache.LookupAsync(
                    principal.TenantId,
                    decision.DeploymentName,
                    request,
                    context.RequestAborted);
                if (semanticHit is not null)
                {
                    await WriteCacheHitAsync(
                        context,
                        semanticHit.Entry,
                        records,
                        recordContext,
                        payloadLogger,
                        stopwatch,
                        logger,
                        CacheStatuses.HitSemantic,
                        semanticHit.Similarity);
                    return;
                }
            }
        }

        var reservationUsage = new Usage
        {
            PromptTokens = TokenEstimator.EstimatePrompt(request, mockOptions.Value.TokenPerWord),
            CompletionTokens = request.MaxTokens ?? request.MaxCompletionTokens ?? budgets.DefaultMaxOutputTokens
        };
        reservationUsage.TotalTokens = reservationUsage.PromptTokens + reservationUsage.CompletionTokens;
        var reservationCost = await CalculateCostAsync(
            pricing,
            pricingCatalog,
            decision,
            reservationUsage,
            context.RequestAborted);

        var budgetDecision = await budgets.TryReserveAsync(
            principal,
            app,
            reservationCost,
            context.RequestAborted);
        if (!budgetDecision.Allowed)
        {
            records.TryEnqueue(recordContext.CreateError(
                429,
                "budget_exceeded",
                stopwatch.ElapsedMilliseconds,
                cacheStatus: cacheEligible ? CacheStatuses.Miss : CacheStatuses.Bypass));
            throw GatewayException.BudgetExceeded();
        }

        var reservation = budgetDecision.Reservation;

        ProviderCompletion completion;
        try
        {
            completion = await executor.CompleteAsync(decision, request, headers, context.RequestAborted);
        }
        catch (Exception ex) when (ex is ProviderException or GatewayException)
        {
            await budgets.ReleaseAsync(reservation, CancellationToken.None);
            var status = ex is GatewayException gateway ? gateway.StatusCode : ((ProviderException)ex).StatusCode;
            var code = ex is GatewayException g ? g.Code : ((ProviderException)ex).Code;
            records.TryEnqueue(recordContext.CreateError(
                status,
                code,
                stopwatch.ElapsedMilliseconds,
                cacheStatus: cacheEligible ? CacheStatuses.Miss : CacheStatuses.Bypass));
            throw;
        }

        var response = completion.Response;
        var effective = completion.Decision;

        var estimated = false;
        if (response.Usage is null)
        {
            response.Usage = EstimateUsage(request, response, mockOptions.Value.TokenPerWord);
            estimated = true;
        }

        var cost = await CalculateCostAsync(pricing, pricingCatalog, effective, response.Usage, context.RequestAborted);
        await budgets.CommitAsync(reservation, cost, CancellationToken.None);
        context.Response.Headers[TokenGateHeaders.CostUsd] = FormatCost(cost);
        WriteRoutingHeaders(context, effective);

        records.TryEnqueue(recordContext.CreateSuccess(
            usage: response.Usage,
            estimated: estimated,
            costUsd: cost,
            streamed: false,
            latencyMs: stopwatch.ElapsedMilliseconds,
            ttfbMs: null,
            finishReason: response.Choices.FirstOrDefault()?.FinishReason,
            cacheStatus: cacheEligible ? CacheStatuses.Miss : CacheStatuses.Bypass,
            decision: effective));

        payloadLogger.Capture(
            principal,
            requestId,
            request,
            BuildResponseText(response.Choices.FirstOrDefault()?.Message));

        if (cacheKey is not null && cache.IsStorable(response.Choices.FirstOrDefault()?.FinishReason))
        {
            await StoreResponseAsync(
                cache,
                semanticCache,
                semanticEligible,
                cacheKey,
                principal.TenantId,
                effective.DeploymentName,
                request,
                response,
                cost,
                context.RequestAborted);
        }

        logger.LogInformation(
            "chat.completion tenant={TenantId} request={RequestId} deployment={Deployment} fallbackFrom={FallbackFrom} route={Route} promptTokens={PromptTokens} completionTokens={CompletionTokens} costUsd={CostUsd} latencyMs={LatencyMs} cache={Cache}",
            principal.TenantId,
            requestId,
            effective.DeploymentName,
            effective.FallbackFrom,
            effective.Reason,
            response.Usage.PromptTokens,
            response.Usage.CompletionTokens,
            cost,
            stopwatch.ElapsedMilliseconds,
            context.Response.Headers[TokenGateHeaders.Cache].ToString());

        await context.Response.WriteAsJsonAsync(response, JsonDefaults.Api, context.RequestAborted);
    }

    private static async Task HandleStreamingAsync(
        HttpContext context,
        ChatRequest request,
        IProviderExecutor executor,
        IPricingService pricing,
        IPricingCatalog pricingCatalog,
        IRequestRecordWriter records,
        IChatCache cache,
        ISemanticCache semanticCache,
        BudgetService budgets,
        string? cacheKey,
        bool cacheEligible,
        bool semanticEligible,
        bool refreshCache,
        MockProviderOptions mockOptions,
        PayloadLogger payloadLogger,
        RouteDecision decision,
        RecordContext recordContext,
        bool clientWantsUsage,
        Stopwatch stopwatch,
        ILogger logger)
    {
        if (cacheKey is not null && !refreshCache)
        {
            var entry = await cache.GetAsync(cacheKey, context.RequestAborted);
            if (entry is not null)
            {
                await WriteStreamingCacheHitAsync(
                    context,
                    entry,
                    records,
                    recordContext,
                    payloadLogger,
                    clientWantsUsage,
                    stopwatch,
                    logger,
                    CacheStatuses.HitExact,
                    similarity: null);
                return;
            }

            if (semanticEligible)
            {
                var semanticHit = await semanticCache.LookupAsync(
                    recordContext.Principal.TenantId,
                    decision.DeploymentName,
                    request,
                    context.RequestAborted);
                if (semanticHit is not null)
                {
                    await WriteStreamingCacheHitAsync(
                        context,
                        semanticHit.Entry,
                        records,
                        recordContext,
                        payloadLogger,
                        clientWantsUsage,
                        stopwatch,
                        logger,
                        CacheStatuses.HitSemantic,
                        semanticHit.Similarity);
                    return;
                }
            }
        }

        var estimatedUsage = new Usage
        {
            PromptTokens = TokenEstimator.EstimatePrompt(request, mockOptions.TokenPerWord),
            CompletionTokens = request.MaxTokens ?? request.MaxCompletionTokens ?? budgets.DefaultMaxOutputTokens
        };
        estimatedUsage.TotalTokens = estimatedUsage.PromptTokens + estimatedUsage.CompletionTokens;
        var estimatedCost = await CalculateCostAsync(
            pricing,
            pricingCatalog,
            decision,
            estimatedUsage,
            context.RequestAborted);

        var app = recordContext.Headers.GetValueOrDefault(TokenGateHeaders.App) ?? recordContext.Principal.DefaultApp;
        var budgetDecision = await budgets.TryReserveAsync(
            recordContext.Principal,
            app,
            estimatedCost,
            context.RequestAborted);
        if (!budgetDecision.Allowed)
        {
            records.TryEnqueue(recordContext.CreateError(
                429,
                "budget_exceeded",
                stopwatch.ElapsedMilliseconds,
                cacheStatus: cacheEligible ? CacheStatuses.Miss : CacheStatuses.Bypass));
            throw GatewayException.BudgetExceeded();
        }

        var reservation = budgetDecision.Reservation;

        context.Response.Headers[TokenGateHeaders.CostUsd] = FormatCost(estimatedCost);

        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        var streamState = new StreamExecutionState();
        context.Response.OnStarting(() =>
        {
            var served = streamState.Decision ?? decision;
            WriteRoutingHeaders(context, served);
            return Task.CompletedTask;
        });

        Usage? usage = null;
        int? ttfbMs = null;
        string? finishReason = null;
        var content = new StringBuilder();
        List<JsonElement>? toolCalls = null;

        try
        {
            await foreach (var chunk in executor.StreamAsync(
                               decision,
                               request,
                               recordContext.Headers,
                               streamState,
                               context.RequestAborted))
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

                    if (choice.Delta.ToolCalls is { Count: > 0 })
                    {
                        toolCalls ??= [];
                        toolCalls.AddRange(choice.Delta.ToolCalls.Select(toolCall => toolCall.Clone()));
                    }

                    if (choice.FinishReason is not null)
                    {
                        finishReason = choice.FinishReason;
                    }
                }

                await WriteSseAsync(context, chunk, context.RequestAborted);
            }

            var effective = streamState.Decision ?? decision;

            var estimated = usage is null;
            usage ??= new Usage
            {
                PromptTokens = TokenEstimator.EstimatePrompt(request, mockOptions.TokenPerWord),
                CompletionTokens = TokenEstimator.Estimate(content.ToString(), mockOptions.TokenPerWord)
            };
            usage.TotalTokens = usage.PromptTokens + usage.CompletionTokens;

            var cost = await CalculateCostAsync(pricing, pricingCatalog, effective, usage, context.RequestAborted);
            await budgets.CommitAsync(reservation, cost, CancellationToken.None);
            records.TryEnqueue((recordContext with { Decision = effective }).CreateSuccess(
                usage,
                estimated,
                cost,
                streamed: true,
                latencyMs: stopwatch.ElapsedMilliseconds,
                ttfbMs: ttfbMs,
                finishReason: finishReason,
                cacheStatus: cacheEligible ? CacheStatuses.Miss : CacheStatuses.Bypass));

            payloadLogger.Capture(
                recordContext.Principal,
                recordContext.RequestId,
                request,
                BuildResponseText(content.ToString(), toolCalls));

            logger.LogInformation(
                "chat.stream tenant={TenantId} request={RequestId} deployment={Deployment} fallbackFrom={FallbackFrom} promptTokens={PromptTokens} completionTokens={CompletionTokens} costUsd={CostUsd} estimated={Estimated}",
                recordContext.Principal.TenantId,
                recordContext.RequestId,
                effective.DeploymentName,
                effective.FallbackFrom,
                usage.PromptTokens,
                usage.CompletionTokens,
                cost,
                estimated);

            await context.Response.WriteAsync("data: [DONE]\n\n", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);

            if (cacheKey is not null &&
                cache.IsStorable(finishReason) &&
                (content.Length > 0 || toolCalls is { Count: > 0 }))
            {
                var cachedResponse = new ChatCompletionResponse
                {
                    Id = "chatcmpl-" + Ulid.NewUlid(),
                    Created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Model = effective.Deployment.Model ?? request.Model,
                    Choices =
                    [
                        new ChatChoice
                        {
                            Index = 0,
                            Message = BuildAssistantMessage(content.ToString(), toolCalls),
                            FinishReason = finishReason
                        }
                    ],
                    Usage = usage
                };

                await StoreResponseAsync(
                    cache,
                    semanticCache,
                    semanticEligible,
                    cacheKey,
                    recordContext.Principal.TenantId,
                    effective.DeploymentName,
                    request,
                    cachedResponse,
                    cost,
                    CancellationToken.None);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            await budgets.ReleaseAsync(reservation, CancellationToken.None);
            records.TryEnqueue((recordContext with { Decision = streamState.Decision ?? decision }).CreateError(
                499,
                "client_disconnected",
                stopwatch.ElapsedMilliseconds,
                usage,
                cacheEligible ? CacheStatuses.Miss : CacheStatuses.Bypass));
        }
        catch (Exception ex) when (ex is ProviderException or GatewayException)
        {
            await budgets.ReleaseAsync(reservation, CancellationToken.None);
            var effective = streamState.Decision ?? decision;
            var status = ex is GatewayException gateway ? gateway.StatusCode : ((ProviderException)ex).StatusCode;
            var code = ex is GatewayException g ? g.Code : ((ProviderException)ex).Code;
            records.TryEnqueue((recordContext with { Decision = effective }).CreateError(
                status,
                code,
                stopwatch.ElapsedMilliseconds,
                usage,
                cacheEligible ? CacheStatuses.Miss : CacheStatuses.Bypass));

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

    private static async Task WriteCacheHitAsync(
        HttpContext context,
        CacheEntry entry,
        IRequestRecordWriter records,
        RecordContext recordContext,
        PayloadLogger payloadLogger,
        Stopwatch stopwatch,
        ILogger logger,
        string cacheStatus,
        double? similarity)
    {
        context.Response.Headers[TokenGateHeaders.Cache] = cacheStatus;
        context.Response.Headers[TokenGateHeaders.CostUsd] = FormatCost(0m);
        context.Response.Headers[TokenGateHeaders.TokensSaved] =
            entry.TokensSaved.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers[TokenGateHeaders.ModelUsed] = entry.Deployment;
        context.Response.Headers[TokenGateHeaders.RouteReason] =
            cacheStatus == CacheStatuses.HitSemantic ? "cache:semantic-hit" : "cache:hit";
        if (similarity is { } value)
        {
            context.Response.Headers[TokenGateHeaders.Similarity] = SemanticGuard.FormatSimilarity(value);
        }

        var usage = entry.Response.Usage ?? new Usage();
        records.TryEnqueue(recordContext.CreateSuccess(
            usage,
            estimated: false,
            costUsd: 0m,
            streamed: false,
            latencyMs: stopwatch.ElapsedMilliseconds,
            ttfbMs: null,
            finishReason: entry.Response.Choices.FirstOrDefault()?.FinishReason,
            cacheStatus: cacheStatus,
            tokensSaved: entry.TokensSaved,
            costAvoidedUsd: entry.CostAvoidedUsd,
            similarity: similarity));

        payloadLogger.Capture(
            recordContext.Principal,
            recordContext.RequestId,
            recordContext.Request,
            BuildResponseText(entry.Response.Choices.FirstOrDefault()?.Message));

        logger.LogInformation(
            "chat.cache.hit tenant={TenantId} request={RequestId} deployment={Deployment} cache={Cache} similarity={Similarity} tokensSaved={TokensSaved} costAvoidedUsd={CostAvoidedUsd} latencyMs={LatencyMs}",
            recordContext.Principal.TenantId,
            recordContext.RequestId,
            entry.Deployment,
            cacheStatus,
            similarity,
            entry.TokensSaved,
            entry.CostAvoidedUsd,
            stopwatch.ElapsedMilliseconds);

        await context.Response.WriteAsJsonAsync(entry.Response, JsonDefaults.Api, context.RequestAborted);
    }

    private static async Task WriteStreamingCacheHitAsync(
        HttpContext context,
        CacheEntry entry,
        IRequestRecordWriter records,
        RecordContext recordContext,
        PayloadLogger payloadLogger,
        bool clientWantsUsage,
        Stopwatch stopwatch,
        ILogger logger,
        string cacheStatus,
        double? similarity)
    {
        context.Response.Headers[TokenGateHeaders.Cache] = cacheStatus;
        context.Response.Headers[TokenGateHeaders.CostUsd] = FormatCost(0m);
        context.Response.Headers[TokenGateHeaders.TokensSaved] =
            entry.TokensSaved.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers[TokenGateHeaders.ModelUsed] = entry.Deployment;
        context.Response.Headers[TokenGateHeaders.RouteReason] =
            cacheStatus == CacheStatuses.HitSemantic ? "cache:semantic-hit" : "cache:hit";
        if (similarity is { } value)
        {
            context.Response.Headers[TokenGateHeaders.Similarity] = SemanticGuard.FormatSimilarity(value);
        }

        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        try
        {
            await context.Response.StartAsync(context.RequestAborted);
            var ttfbMs = (int)stopwatch.ElapsedMilliseconds;

            foreach (var chunk in BuildReplayChunks(entry.Response, clientWantsUsage))
            {
                await WriteSseAsync(context, chunk, context.RequestAborted);
            }

            await context.Response.WriteAsync("data: [DONE]\n\n", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);

            var usage = entry.Response.Usage ?? new Usage();
            records.TryEnqueue(recordContext.CreateSuccess(
                usage,
                estimated: false,
                costUsd: 0m,
                streamed: true,
                latencyMs: stopwatch.ElapsedMilliseconds,
                ttfbMs: ttfbMs,
                finishReason: entry.Response.Choices.FirstOrDefault()?.FinishReason,
                cacheStatus: cacheStatus,
                tokensSaved: entry.TokensSaved,
                costAvoidedUsd: entry.CostAvoidedUsd,
                similarity: similarity));

            payloadLogger.Capture(
                recordContext.Principal,
                recordContext.RequestId,
                recordContext.Request,
                BuildResponseText(entry.Response.Choices.FirstOrDefault()?.Message));

            logger.LogInformation(
                "chat.cache.stream.hit tenant={TenantId} request={RequestId} deployment={Deployment} cache={Cache} similarity={Similarity} tokensSaved={TokensSaved} costAvoidedUsd={CostAvoidedUsd} latencyMs={LatencyMs}",
                recordContext.Principal.TenantId,
                recordContext.RequestId,
                entry.Deployment,
                cacheStatus,
                similarity,
                entry.TokensSaved,
                entry.CostAvoidedUsd,
                stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            records.TryEnqueue(recordContext.CreateError(
                499,
                "client_disconnected",
                stopwatch.ElapsedMilliseconds,
                entry.Response.Usage,
                cacheStatus));
        }
    }

    private static void WriteRoutingHeaders(HttpContext context, RouteDecision decision)
    {
        context.Response.Headers[TokenGateHeaders.ModelUsed] = decision.DeploymentName;
        context.Response.Headers[TokenGateHeaders.RouteReason] = decision.Reason;
        context.Response.Headers[TokenGateHeaders.FallbackFrom] = decision.FallbackFrom ?? string.Empty;
        context.Response.Headers[TokenGateHeaders.Variant] = decision.Variant ?? string.Empty;
    }

    private static async Task StoreResponseAsync(
        IChatCache cache,
        ISemanticCache semanticCache,
        bool semanticEligible,
        string cacheKey,
        string tenantId,
        string deployment,
        ChatRequest request,
        ChatCompletionResponse response,
        decimal cost,
        CancellationToken cancellationToken)
    {
        var usage = response.Usage ?? new Usage();
        var entry = new CacheEntry
        {
            TenantId = tenantId,
            Deployment = deployment,
            Response = response,
            CreatedAt = DateTimeOffset.UtcNow,
            TokensSaved = usage.TotalTokens > 0 ? usage.TotalTokens : usage.PromptTokens + usage.CompletionTokens,
            CostAvoidedUsd = cost
        };

        await cache.StoreAsync(cacheKey, entry, cancellationToken);

        if (semanticEligible)
        {
            await semanticCache.StoreAsync(tenantId, deployment, request, entry, cancellationToken);
        }
    }

    private static ChatMessage BuildAssistantMessage(string content, List<JsonElement>? toolCalls)
    {
        var message = ChatMessage.Text("assistant", content);
        if (toolCalls is { Count: > 0 })
        {
            message.ToolCalls = toolCalls;
        }

        return message;
    }

    private static string? BuildResponseText(ChatMessage? message) =>
        message is null ? null : BuildResponseText(message.GetText(), message.ToolCalls);

    private static string? BuildResponseText(string content, List<JsonElement>? toolCalls)
    {
        if (toolCalls is { Count: > 0 })
        {
            var calls = JsonSerializer.Serialize(toolCalls, JsonDefaults.Api);
            return string.IsNullOrEmpty(content) ? $"[tool_calls: {calls}]" : $"{content}\n[tool_calls: {calls}]";
        }

        return string.IsNullOrEmpty(content) ? null : content;
    }

    private static IEnumerable<ChatCompletionChunk> BuildReplayChunks(
        ChatCompletionResponse response,
        bool includeUsage)
    {
        var choice = response.Choices.FirstOrDefault();
        var id = "chatcmpl-" + Ulid.NewUlid();
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var model = response.Model;

        yield return new ChatCompletionChunk
        {
            Id = id,
            Created = created,
            Model = model,
            SystemFingerprint = response.SystemFingerprint,
            Choices = [new ChunkChoice { Index = 0, Delta = new ChatDelta { Role = "assistant" } }]
        };

        var text = choice?.Message.GetText() ?? string.Empty;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        const int chunkWords = 6;
        for (var offset = 0; offset < words.Length; offset += chunkWords)
        {
            var content = string.Join(' ', words.Skip(offset).Take(chunkWords));
            if (offset + chunkWords < words.Length)
            {
                content += " ";
            }

            yield return new ChatCompletionChunk
            {
                Id = id,
                Created = created,
                Model = model,
                SystemFingerprint = response.SystemFingerprint,
                Choices = [new ChunkChoice { Index = 0, Delta = new ChatDelta { Content = content } }]
            };
        }

        if (choice?.Message.ToolCalls is { Count: > 0 } toolCalls)
        {
            yield return new ChatCompletionChunk
            {
                Id = id,
                Created = created,
                Model = model,
                SystemFingerprint = response.SystemFingerprint,
                Choices = [new ChunkChoice { Index = 0, Delta = new ChatDelta { ToolCalls = toolCalls } }]
            };
        }

        yield return new ChatCompletionChunk
        {
            Id = id,
            Created = created,
            Model = model,
            SystemFingerprint = response.SystemFingerprint,
            Choices =
            [
                new ChunkChoice
                {
                    Index = 0,
                    Delta = new ChatDelta(),
                    FinishReason = choice?.FinishReason ?? "stop"
                }
            ],
            Usage = includeUsage ? response.Usage : null
        };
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
            string? finishReason,
            string cacheStatus = CacheStatuses.Miss,
            int tokensSaved = 0,
            decimal costAvoidedUsd = 0m,
            double? similarity = null,
            RouteDecision? decision = null)
        {
            var record = CreateBase(200, null, latencyMs, usage, streamed, ttfbMs, cacheStatus, decision);
            record.TokensEstimated = estimated;
            record.CostUsd = costUsd;
            record.FinishReason = finishReason;
            record.TokensSaved = tokensSaved;
            record.CostAvoidedUsd = costAvoidedUsd;
            record.Similarity = similarity;
            return record;
        }

        public RequestRecord CreateError(
            int statusCode,
            string? errorCode,
            long latencyMs,
            Usage? usage = null,
            string cacheStatus = CacheStatuses.Miss) =>
            CreateBase(statusCode, errorCode, latencyMs, usage, streamed: Request.Stream, ttfbMs: null, cacheStatus, decision: null);

        private RequestRecord CreateBase(
            int statusCode,
            string? errorCode,
            long latencyMs,
            Usage? usage,
            bool streamed,
            int? ttfbMs,
            string cacheStatus,
            RouteDecision? decision)
        {
            var effective = decision ?? Decision;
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
                Variant = effective.Variant,
                RequestedModel = Request.Model,
                ServedDeployment = effective.DeploymentName,
                RouteReason = effective.Reason,
                FallbackFrom = effective.FallbackFrom,
                CacheStatus = cacheStatus,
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
