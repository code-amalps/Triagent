using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Triagent.Application.Llm;

namespace Triagent.Infrastructure.Llm;

public static class LlmServiceCollectionExtensions
{
    public static IServiceCollection AddTriagentLlm(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new LlmOptions();
        configuration.GetSection(LlmOptions.SectionName).Bind(options);
        options.Provider = string.IsNullOrWhiteSpace(options.Provider) ? LlmProviders.HeuristicMock : options.Provider.Trim();
        options.FallbackProvider = string.IsNullOrWhiteSpace(options.FallbackProvider) ? null : options.FallbackProvider.Trim();
        options.Pricing ??= new Dictionary<string, LlmModelPrice>(StringComparer.OrdinalIgnoreCase);
        ValidateOptions(options);

        services.AddSingleton(options);
        services.AddSingleton<LlmPriceTable>();
        services.AddScoped<ILlmCallRecorder, LlmCallRecorder>();
        services.AddScoped<ILlmStructuredClient, StructuredLlmService>();

        var primaryFactory = CreateFactory(services, options, isFallback: false);
        if (options.FallbackProvider is null)
        {
            services.AddSingleton<ILlmClient>(primaryFactory);
            return services;
        }

        var fallbackOptions = BuildFallbackOptions(options);
        ValidateOptions(fallbackOptions);
        var fallbackFactory = CreateFactory(services, fallbackOptions, isFallback: true);
        services.AddSingleton<ILlmClient>(provider => new FallbackLlmClient(
            primaryFactory(provider),
            fallbackFactory(provider),
            provider.GetService<ILogger<FallbackLlmClient>>()));
        return services;
    }

    private static Func<IServiceProvider, ILlmClient> CreateFactory(IServiceCollection services, LlmOptions options, bool isFallback)
    {
        switch (options.Provider.ToLowerInvariant())
        {
            case "heuristicmock":
                return _ => new HeuristicMockLlmClient();
            case "scriptedmock" when !isFallback:
                services.AddSingleton<ScriptedMockLlmClient>();
                return provider => provider.GetRequiredService<ScriptedMockLlmClient>();
            case "openaicompatible":
                EnsureHttpUrl(options.BaseUrl, Key(isFallback, "BaseUrl"));
                if (string.IsNullOrWhiteSpace(options.Model))
                    throw new InvalidOperationException($"{Key(isFallback, "Model")} is required for the OpenAiCompatible provider.");
                return provider => new OpenAiCompatibleLlmClient(
                    CreateHttpClient(options),
                    options,
                    provider.GetService<TimeProvider>() ?? TimeProvider.System,
                    provider.GetService<ILogger<OpenAiCompatibleLlmClient>>());
            case "azureopenai":
                EnsureHttpUrl(options.Endpoint, Key(isFallback, "Endpoint"));
                if (string.IsNullOrWhiteSpace(options.Deployment))
                    throw new InvalidOperationException($"{Key(isFallback, "Deployment")} is required for the AzureOpenAi provider.");
                if (string.IsNullOrWhiteSpace(options.ApiVersion))
                    throw new InvalidOperationException($"{Key(isFallback, "ApiVersion")} is required for the AzureOpenAi provider.");
                if (string.IsNullOrWhiteSpace(options.ApiKey) && !options.UseEntraAuth)
                    throw new InvalidOperationException($"{Key(isFallback, "ApiKey")} is required for the AzureOpenAi provider unless {Key(isFallback, "UseEntraAuth")} is true.");
                return provider => new AzureOpenAiLlmClient(
                    CreateHttpClient(options),
                    options,
                    provider.GetService<TimeProvider>() ?? TimeProvider.System,
                    provider.GetService<IAzureAccessTokenProvider>(),
                    provider.GetService<ILogger<AzureOpenAiLlmClient>>());
            default:
                if (isFallback)
                    throw new InvalidOperationException(
                        $"Unsupported LLM fallback provider '{options.Provider}'. Supported providers: {LlmProviders.HeuristicMock}, {LlmProviders.OpenAiCompatible}, {LlmProviders.AzureOpenAi}.");
                throw new InvalidOperationException(
                    $"Unsupported LLM provider '{options.Provider}'. Supported providers: {LlmProviders.HeuristicMock}, {LlmProviders.ScriptedMock}, {LlmProviders.OpenAiCompatible}, {LlmProviders.AzureOpenAi}.");
        }
    }

    private static LlmOptions BuildFallbackOptions(LlmOptions options) => new()
    {
        Provider = options.FallbackProvider!,
        BaseUrl = options.FallbackBaseUrl,
        ApiKey = options.FallbackApiKey,
        Model = options.FallbackModel,
        Endpoint = options.FallbackEndpoint,
        Deployment = options.FallbackDeployment,
        ApiVersion = string.IsNullOrWhiteSpace(options.FallbackApiVersion) ? options.ApiVersion : options.FallbackApiVersion,
        UseEntraAuth = options.FallbackUseEntraAuth,
        UseJsonSchema = options.UseJsonSchema,
        StorePrompts = options.StorePrompts,
        MaxRetries = options.MaxRetries,
        RetryBaseDelayMs = options.RetryBaseDelayMs,
        TimeoutSeconds = options.TimeoutSeconds,
        CircuitBreakerFailureThreshold = options.CircuitBreakerFailureThreshold,
        CircuitBreakerBreakSeconds = options.CircuitBreakerBreakSeconds,
        Pricing = options.Pricing
    };

    private static string Key(bool isFallback, string name) => isFallback ? "Llm:Fallback" + name : "Llm:" + name;

    private static void ValidateOptions(LlmOptions options)
    {
        if (options.TimeoutSeconds <= 0)
            throw new InvalidOperationException("Llm:TimeoutSeconds must be positive.");
        if (options.MaxRetries is < 0 or > 5)
            throw new InvalidOperationException("Llm:MaxRetries must be between 0 and 5.");
        if (options.RetryBaseDelayMs < 0)
            throw new InvalidOperationException("Llm:RetryBaseDelayMs cannot be negative.");
        if (options.CircuitBreakerFailureThreshold < 1)
            throw new InvalidOperationException("Llm:CircuitBreakerFailureThreshold must be at least 1.");
        if (options.CircuitBreakerBreakSeconds <= 0)
            throw new InvalidOperationException("Llm:CircuitBreakerBreakSeconds must be positive.");
        foreach (var (model, price) in options.Pricing)
        {
            if (price is null || price.InputPerMillionUsd < 0 || price.OutputPerMillionUsd < 0)
                throw new InvalidOperationException($"Llm:Pricing:{model} rates must be non-negative.");
        }
    }

    private static void EnsureHttpUrl(string? value, string key)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException($"{key} must be an absolute http(s) URL without user information, query, or fragment.");
        }
    }

    private static HttpClient CreateHttpClient(LlmOptions options) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = options.Timeout
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
}
