using Triagent.Api.Middleware;
using Triagent.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Triagent.Api.Tenancy;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Services.AddSingleton<TriagentTelemetry>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IJobTenantScope, JobTenantScope>();
builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
builder.Services.AddScoped<TenantSaveChangesInterceptor>();
var connectionString = builder.Configuration.GetConnectionString("Triagent")
    ?? throw new InvalidOperationException("ConnectionStrings:Triagent must be configured.");
builder.Services.AddDbContext<TriagentDbContext>((serviceProvider, options) =>
    options.UseNpgsql(connectionString)
        .AddInterceptors(serviceProvider.GetRequiredService<TenantSaveChangesInterceptor>()));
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
