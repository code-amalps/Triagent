using Triagent.Api.Middleware;
using Triagent.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Cryptography;
using Triagent.Api.Tenancy;
using Triagent.Api.Authentication;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Authentication.Allowlisted;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Services.AddSingleton<TriagentTelemetry>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IJobTenantScope, JobTenantScope>();
builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
builder.Services.AddScoped<TenantSaveChangesInterceptor>();
var jwtSettings = JwtAuthSettings.FromConfiguration(builder.Configuration, builder.Environment);
builder.Services.AddSingleton(jwtSettings);
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options => jwtSettings.Configure(options));
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", context => System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});
if (jwtSettings.UsesDevelopmentIssuer)
{
    var passwordHasher = new PasswordHasher<User>();
    var dummyPasswordHash = passwordHasher.HashPassword(new User(), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    builder.Services.AddSingleton<IPasswordHasher<User>>(passwordHasher);
    builder.Services.AddSingleton(dummyPasswordHash);
    builder.Services.AddScoped<AuthenticationUserStore>();
    builder.Services.AddScoped<DevJwtTokenIssuer>();
}
builder.Services.AddSingleton(TimeProvider.System);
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
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health/live", () => Results.Ok(new { status = "live" })).AllowAnonymous();
app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" })).AllowAnonymous();
app.MapAuthEndpoints();

app.Run();
