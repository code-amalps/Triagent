using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Scalar.AspNetCore;
using TokenGate.Api.Auth;
using TokenGate.Api.Endpoints;
using TokenGate.Api.Logging;
using TokenGate.Api.Middleware;
using TokenGate.Api.Operations;
using TokenGate.Api.RateLimiting;
using TokenGate.Api.Routing;
using TokenGate.Cache;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Core.Budgets;
using TokenGate.Core.Caching;
using TokenGate.Core.Configuration;
using TokenGate.Core.Errors;
using TokenGate.Core.Metering;
using TokenGate.Core.Models;
using TokenGate.Core.Pricing;
using TokenGate.Core.Providers;
using TokenGate.Core.Resilience;
using TokenGate.Core.Routing;
using TokenGate.Evaluation.Redaction;
using TokenGate.Persistence;
using TokenGate.Persistence.Auth;
using TokenGate.Providers;
using TokenGate.Providers.Mock;
using TokenGate.Workers.Evaluation;

var builder = WebApplication.CreateBuilder(args);

var limitOptions = builder.Configuration.GetSection("Limits").Get<LimitOptions>() ?? new LimitOptions();
builder.WebHost.ConfigureKestrel(options =>
{
    if (limitOptions.MaxRequestBodyBytes > 0)
    {
        options.Limits.MaxRequestBodySize = limitOptions.MaxRequestBodyBytes;
    }
});

builder.Services.AddOptions<HostOptions>()
    .Configure<IOptions<LimitOptions>>((options, limits) =>
        options.ShutdownTimeout = TimeSpan.FromSeconds(Math.Max(1, limits.Value.ShutdownTimeoutSeconds)));
builder.Services.Configure<LimitOptions>(builder.Configuration.GetSection("Limits"));
builder.Services.Configure<RateLimitOptions>(builder.Configuration.GetSection("RateLimit"));
builder.Services.Configure<ClusterOptions>(builder.Configuration.GetSection("Cluster"));
builder.Services.AddSingleton<KeyRateLimiter>();
builder.Services.AddRequestTimeouts(options =>
{
    var limits = builder.Configuration.GetSection("Limits").Get<LimitOptions>() ?? new LimitOptions();
    options.DefaultPolicy = new RequestTimeoutPolicy
    {
        Timeout = TimeSpan.FromSeconds(Math.Max(1, limits.RequestTimeoutSeconds)),
        TimeoutStatusCode = StatusCodes.Status504GatewayTimeout,
        WriteTimeoutResponse = context =>
        {
            context.Response.ContentType = "application/json";
            return context.Response.WriteAsJsonAsync(
                OpenAiErrorEnvelope.Create(
                    "The request exceeded the gateway timeout.",
                    "server_error",
                    "request_timeout"),
                JsonDefaults.Api);
        }
    };
});

builder.Services.AddProblemDetails();
var telemetryConnectionString = builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
if (!string.IsNullOrWhiteSpace(telemetryConnectionString))
{
    builder.Services.AddOpenTelemetry().UseAzureMonitor(options =>
        options.ConnectionString = telemetryConnectionString);
}
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    options.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});

builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info.Title = "TokenGate API";
        document.Info.Description =
            "OpenAI-compatible gateway API plus the admin console API. Use a gateway key for /v1 and an admin or viewer key for /admin/v1.";
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "TokenGate key",
            Description = "Authorization: Bearer tg_..."
        };
        return Task.CompletedTask;
    });
});

builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection("Auth"));
builder.Services.Configure<RoutingOptions>(builder.Configuration.GetSection("Routing"));
builder.Services.Configure<CacheOptions>(builder.Configuration.GetSection("Cache"));
builder.Services.Configure<BudgetOptions>(builder.Configuration.GetSection("Budgets"));
builder.Services.Configure<DatabaseOptions>(builder.Configuration.GetSection("Database"));
builder.Services.Configure<RedisOptions>(builder.Configuration.GetSection("Redis"));
builder.Services.Configure<MockProviderOptions>(builder.Configuration.GetSection("Providers:Mock"));
builder.Services.Configure<OpenAiCompatibleOptions>(builder.Configuration.GetSection("Providers:OpenAICompat"));
builder.Services.Configure<AzureOpenAiOptions>(builder.Configuration.GetSection("Providers:AzureOpenAI"));
builder.Services.Configure<PayloadLoggingOptions>(builder.Configuration.GetSection("PayloadLogging"));
builder.Services.Configure<EvaluationOptions>(builder.Configuration.GetSection("Evaluation"));
builder.Services.Configure<RedactionOptions>(builder.Configuration.GetSection("Redaction"));
builder.Services.Configure<TrimmingOptions>(builder.Configuration.GetSection("Trimming"));
builder.Services.Configure<EmbeddingOptions>(builder.Configuration.GetSection("Embeddings"));

builder.Services.AddHttpClient("providers", client =>
{
    client.Timeout = TimeSpan.FromSeconds(100);
});

builder.Services.AddHttpClient("embeddings", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});

var embeddingProvider = builder.Configuration["Embeddings:Provider"] ?? "Mock";
if (embeddingProvider.Equals("OpenAICompat", StringComparison.OrdinalIgnoreCase) ||
    embeddingProvider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase) ||
    embeddingProvider.Equals("AzureOpenAI", StringComparison.OrdinalIgnoreCase) ||
    embeddingProvider.Equals("Azure", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<IEmbedder>(serviceProvider => new OpenAiEmbedder(
        serviceProvider.GetRequiredService<IHttpClientFactory>(),
        serviceProvider.GetRequiredService<IOptions<EmbeddingOptions>>().Value));
}
else if (!embeddingProvider.Equals("Mock", StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException(
        $"Unknown Embeddings:Provider '{embeddingProvider}'. Use Mock, OpenAICompat or AzureOpenAI.");
}

builder.Services.AddSingleton<MockProvider>();
builder.Services.AddSingleton<IProvider>(sp => sp.GetRequiredService<MockProvider>());
builder.Services.AddSingleton<IProvider, OpenAiCompatibleProvider>();
builder.Services.AddSingleton<IProvider, AzureOpenAiProvider>();
builder.Services.AddSingleton<IProviderRegistry, ProviderRegistry>();
builder.Services.AddSingleton<ConfiguredApiKeyStore>();
builder.Services.AddSingleton<RoutingConfigStore>();
builder.Services.AddSingleton<IResilienceOptionsProvider>(sp => sp.GetRequiredService<RoutingConfigStore>());
builder.Services.AddHostedService<TokenGate.Api.Routing.RoutingConfigSynchronizer>();
builder.Services.AddSingleton<RoutingEngine>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<CircuitBreaker>();
builder.Services.AddSingleton<IProviderExecutor, ProviderExecutor>();
builder.Services.AddSingleton<IDeploymentResolver, DeploymentResolver>();
builder.Services.AddSingleton<IPricingService, DeploymentPricingService>();
builder.Services.AddSingleton<IRedactor>(sp => new RegexRedactor(
    sp.GetRequiredService<IOptions<RedactionOptions>>().Value.CustomPatterns));
builder.Services.AddSingleton<PayloadLogger>();
builder.Services.AddScoped<TokenGate.Api.Evaluation.EvalQueryService>();

builder.Services.AddSingleton<InMemorySpendStore>();
builder.Services.AddSingleton(sp => new RedisSpendStore(
    sp.GetRequiredService<IOptions<RedisOptions>>().Value,
    sp.GetRequiredService<IOptions<BudgetOptions>>().Value,
    sp.GetRequiredService<ILogger<RedisSpendStore>>()));
builder.Services.AddSingleton<ISpendStore>(sp =>
{
    var budgets = sp.GetRequiredService<IOptions<BudgetOptions>>().Value;
    var redis = sp.GetRequiredService<IOptions<RedisOptions>>().Value;

    if (string.Equals(budgets.Store, "Redis", StringComparison.OrdinalIgnoreCase))
    {
        if (redis.Enabled && !string.IsNullOrWhiteSpace(redis.ConnectionString))
        {
            return sp.GetRequiredService<RedisSpendStore>();
        }

        sp.GetRequiredService<ILoggerFactory>()
            .CreateLogger("TokenGate.Budgets")
            .LogWarning("Budget store is Redis but Redis is disabled; using in-memory spend counters.");
    }

    return sp.GetRequiredService<InMemorySpendStore>();
});
builder.Services.AddSingleton<IAlertSink, ConsoleAlertSink>();
builder.Services.AddSingleton<IAlertSink>(sp => new WebhookAlertSink(
    new HttpClient { Timeout = Timeout.InfiniteTimeSpan },
    sp.GetRequiredService<IOptionsMonitor<BudgetOptions>>(),
    sp.GetRequiredService<ILogger<WebhookAlertSink>>()));
builder.Services.AddSingleton<IAlertDispatcher, AlertDispatcher>();
builder.Services.AddSingleton<SpendInitializationCache>();
builder.Services.AddSingleton<BudgetCatalogCache>();
builder.Services.AddScoped<BudgetService>();

builder.Services.AddTokenGatePersistence();
builder.Services.AddTokenGateCache();
builder.Services.AddSingleton<TrimmingMetrics>();
builder.Services.AddSingleton(serviceProvider => new PromptTrimmer(
    serviceProvider.GetRequiredService<IOptions<TrimmingOptions>>().Value,
    serviceProvider.GetRequiredService<TrimmingMetrics>(),
    serviceProvider.GetRequiredService<IOptions<MockProviderOptions>>().Value.TokenPerWord));
builder.Services.AddSingleton<IApiKeyStore, CompositeApiKeyStore>();
builder.Services.AddSingleton<ApiKeyUsageTracker>();
builder.Services.AddHostedService<TokenGate.Api.Background.ApiKeyUsageFlushService>();
builder.Services.AddSingleton<EvalWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<EvalWorker>());

var app = builder.Build();

// The migration job in Kubernetes and the deploy scripts run the published API with --migrate.
// It applies pending migrations and exits before any hosted service or socket starts.
if (args.Any(argument => string.Equals(argument, "--migrate", StringComparison.OrdinalIgnoreCase)))
{
    await DatabaseInitializer.MigrateAsync(app.Services, failFast: true);
    Console.WriteLine("TokenGate database migrations applied.");
    await app.DisposeAsync();
    return;
}

var backupTarget = OptionValue(args, "--backup");
var restoreSource = OptionValue(args, "--restore");
if (backupTarget is not null || restoreSource is not null)
{
    try
    {
        if (backupTarget is not null)
        {
            await DatabaseOperations.BackupAsync(
                app.Services,
                backupTarget,
                args.Any(argument => string.Equals(argument, "--force", StringComparison.OrdinalIgnoreCase)));
        }
        else
        {
            await DatabaseOperations.RestoreAsync(
                app.Services,
                restoreSource!,
                args.Any(argument => string.Equals(argument, "--yes", StringComparison.OrdinalIgnoreCase)));
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex.Message);
        Environment.ExitCode = 1;
    }

    await app.DisposeAsync();
    return;
}

var allowedProviderHosts = app.Configuration.GetSection("Providers:AllowedHosts").Get<string[]>() ?? [];
var providerHostErrors = new List<string>();
foreach (var (name, url) in new[]
         {
             ("Providers:OpenAICompat:BaseUrl", app.Configuration["Providers:OpenAICompat:BaseUrl"]),
             ("Providers:AzureOpenAI:Endpoint", app.Configuration["Providers:AzureOpenAI:Endpoint"]),
             ("Embeddings:BaseUrl", app.Configuration["Embeddings:BaseUrl"]),
             ("Embeddings:Endpoint", app.Configuration["Embeddings:Endpoint"])
         })
{
    if (!ProviderHostPolicy.IsAllowed(url, allowedProviderHosts))
    {
        providerHostErrors.Add($"{name} is not on Providers:AllowedHosts: {url}");
    }
}

var configuredRouting = app.Configuration.GetSection("Routing").Get<RoutingOptions>() ?? new RoutingOptions();
providerHostErrors.AddRange(ProviderHostPolicy.Validate(configuredRouting, allowedProviderHosts));
if (providerHostErrors.Count > 0)
{
    throw new InvalidOperationException(
        "Provider endpoint validation failed: " + string.Join(" | ", providerHostErrors));
}

await DatabaseInitializer.InitializeAsync(app.Services);

app.UseMiddleware<GatewayExceptionMiddleware>();
app.UseMiddleware<RequestSizeLimitMiddleware>();
app.UseRequestTimeouts();
app.UseMiddleware<GatewayAuthenticationMiddleware>();
app.UseMiddleware<KeyRateLimitMiddleware>();

var version = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
    ?? "0.1.0";

app.MapGet("/healthz", () => Results.Json(new
{
    status = "ok",
    service = ProductInfo.Name,
    version,
    timestamp = DateTimeOffset.UtcNow
}));

app.MapGet("/readyz", async (TokenGateDbContext db, IRequestRecordWriter writer, IChatCache cache) =>
{
    var database = "ready";
    try
    {
        if (!await db.Database.CanConnectAsync())
        {
            database = "unavailable";
        }
    }
    catch (Exception)
    {
        database = "unavailable";
    }

    var stats = writer.GetStats();
    return Results.Json(new
    {
        status = database == "ready" ? "ready" : "degraded",
        service = ProductInfo.Name,
        version,
        checks = new
        {
            database,
            cache = cache.Enabled ? cache.ProviderName : "disabled",
            providers = "mock",
            metering = new { stats.Enqueued, stats.Written, stats.Dropped, stats.Failed }
        }
    });
});

app.MapOpenApi("/openapi.json");
app.MapScalarApiReference("/docs", options => options
    .WithOpenApiRoutePattern("/openapi.json")
    .AddPreferredSecuritySchemes(new[] { "Bearer" })
    .WithTitle("TokenGate API"));

app.MapChatEndpoints();
app.MapModelsEndpoints();
app.MapEmbeddingsEndpoints();
app.MapFeedbackEndpoints();
app.MapAdminEndpoints();
app.MapConfigEndpoints();
app.MapExportEndpoints();
app.MapEvalEndpoints();
app.MapAccessEndpoints();
app.MapSetupEndpoints();

app.Run();

static string? OptionValue(string[] arguments, string name)
{
    var index = Array.FindIndex(arguments, argument => string.Equals(argument, name, StringComparison.OrdinalIgnoreCase));
    if (index < 0)
    {
        return null;
    }

    if (index + 1 >= arguments.Length || arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
    {
        throw new InvalidOperationException($"{name} requires a value.");
    }

    return arguments[index + 1];
}

/// <summary>Exposed so integration tests can host the API with WebApplicationFactory.</summary>
public partial class Program;
