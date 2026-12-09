using Triagent.Api.Middleware;
using Triagent.Infrastructure.Telemetry;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Services.AddSingleton<TriagentTelemetry>();
var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" }));

app.Run();
