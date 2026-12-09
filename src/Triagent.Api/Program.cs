using Triagent.Api.Middleware;
using Triagent.Infrastructure.Telemetry;
using Triagent.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Services.AddSingleton<TriagentTelemetry>();
var connectionString = builder.Configuration.GetConnectionString("Triagent")
    ?? throw new InvalidOperationException("ConnectionStrings:Triagent must be configured.");
builder.Services.AddDbContext<TriagentDbContext>(options => options.UseNpgsql(connectionString));
var app = builder.Build();

if (args.Contains("migrate", StringComparer.OrdinalIgnoreCase) || app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
    await db.Database.MigrateAsync();
    if (args.Contains("migrate", StringComparer.OrdinalIgnoreCase)) return;
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" }));

app.Run();
