using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using TokenGate.Api.Auth;
using TokenGate.Api.Endpoints;
using TokenGate.Api.Middleware;
using TokenGate.Api.Routing;
using TokenGate.Core;
using TokenGate.Core.Auth;
using TokenGate.Core.Configuration;
using TokenGate.Core.Pricing;
using TokenGate.Core.Providers;
using TokenGate.Core.Routing;
using TokenGate.Providers;
using TokenGate.Providers.Mock;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    options.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});

builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection("Auth"));
builder.Services.Configure<RoutingOptions>(builder.Configuration.GetSection("Routing"));
builder.Services.Configure<CacheOptions>(builder.Configuration.GetSection("Cache"));
builder.Services.Configure<DatabaseOptions>(builder.Configuration.GetSection("Database"));
builder.Services.Configure<RedisOptions>(builder.Configuration.GetSection("Redis"));
builder.Services.Configure<MockProviderOptions>(builder.Configuration.GetSection("Providers:Mock"));
builder.Services.Configure<OpenAiCompatibleOptions>(builder.Configuration.GetSection("Providers:OpenAICompat"));
builder.Services.Configure<AzureOpenAiOptions>(builder.Configuration.GetSection("Providers:AzureOpenAI"));

builder.Services.AddHttpClient("providers", client =>
{
    client.Timeout = TimeSpan.FromSeconds(100);
});

builder.Services.AddSingleton<MockProvider>();
builder.Services.AddSingleton<IProvider>(sp => sp.GetRequiredService<MockProvider>());
builder.Services.AddSingleton<IProvider, OpenAiCompatibleProvider>();
builder.Services.AddSingleton<IProvider, AzureOpenAiProvider>();
builder.Services.AddSingleton<IProviderRegistry, ProviderRegistry>();
builder.Services.AddSingleton<IApiKeyStore, ConfiguredApiKeyStore>();
builder.Services.AddSingleton<IDeploymentResolver, DeploymentResolver>();
builder.Services.AddSingleton<IPricingService, DeploymentPricingService>();

var app = builder.Build();

app.UseMiddleware<GatewayExceptionMiddleware>();
app.UseMiddleware<GatewayAuthenticationMiddleware>();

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

app.MapGet("/readyz", () => Results.Json(new
{
    status = "ready",
    service = ProductInfo.Name,
    version,
    checks = new
    {
        database = "pending",
        cache = "pending",
        providers = "mock"
    }
}));

app.MapChatEndpoints();
app.MapModelsEndpoints();

app.Run();

/// <summary>Exposed so integration tests can host the API with WebApplicationFactory.</summary>
public partial class Program;
