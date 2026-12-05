using System.Reflection;
using TokenGate.Core;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();

var app = builder.Build();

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

app.Run();

/// <summary>Exposed so integration tests can host the API with WebApplicationFactory.</summary>
public partial class Program;
