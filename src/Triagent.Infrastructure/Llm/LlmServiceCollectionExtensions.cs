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
        options.Pricing ??= new Dictionary<string, LlmModelPrice>(StringComparer.OrdinalIgnoreCase);
        ValidateOptions(options);

        services.AddSingleton(options);
        services.AddSingleton<LlmPriceTable>();
        services.AddScoped<ILlmCallRecorder, LlmCallRecorder>();
        services.AddScoped<ILlmStructuredClient, StructuredLlmService>();

        switch (options.Provider.ToLowerInvariant())
        {
            case "heuristicmock":
                services.AddSingleton<ILlmClient>(_ => new HeuristicMockLlmClient());
                break;
            case "scriptedmock":
                services.AddSingleton<ScriptedMockLlmClient>();
                services.AddSingleton<ILlmClient>(provider => provider.GetRequiredService<ScriptedMockLlmClient>());
                break;
            case "openaicompatible":
                EnsureHttpUrl(options.BaseUrl, "Llm:BaseUrl");
                if (string.IsNullOrWhiteSpace(options.Model))
                    throw new InvalidOperationException("Llm:Model is required for the OpenAiCompatible provider.");
                services.AddSingleton<ILlmClient>(provider => new OpenAiCompatibleLlmClient(
                    CreateHttpClient(options), options, provider.GetService<TimeProvider>() ?? TimeProvider.System));
                break;
            case "azureopenai":
                EnsureHttpUrl(options.Endpoint, "Llm:Endpoint");
                if (string.IsNullOrWhiteSpace(options.Deployment))
                    throw new InvalidOperationException("Llm:Deployment is required for the AzureOpenAi provider.");
                if (string.IsNullOrWhiteSpace(options.ApiVersion))
                    throw new InvalidOperationException("Llm:ApiVersion is required for the AzureOpenAi provider.");
                if (string.IsNullOrWhiteSpace(options.ApiKey) && !options.UseEntraAuth)
                    throw new InvalidOperationException("Llm:ApiKey is required for the AzureOpenAi provider unless Llm:UseEntraAuth is true.");
                services.AddSingleton<ILlmClient>(provider => new AzureOpenAiLlmClient(
                    CreateHttpClient(options),
                    options,
                    provider.GetService<TimeProvider>() ?? TimeProvider.System,
                    provider.GetService<IAzureAccessTokenProvider>()));
                break;
            default:
                throw new InvalidOperationException(
                    $"Unsupported LLM provider '{options.Provider}'. Supported providers: {LlmProviders.HeuristicMock}, {LlmProviders.ScriptedMock}, {LlmProviders.OpenAiCompatible}, {LlmProviders.AzureOpenAi}.");
        }

        return services;
    }

    private static void ValidateOptions(LlmOptions options)
    {
        if (options.TimeoutSeconds <= 0)
            throw new InvalidOperationException("Llm:TimeoutSeconds must be positive.");
        if (options.MaxRetries is < 0 or > 5)
            throw new InvalidOperationException("Llm:MaxRetries must be between 0 and 5.");
        if (options.RetryBaseDelayMs < 0)
            throw new InvalidOperationException("Llm:RetryBaseDelayMs cannot be negative.");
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
