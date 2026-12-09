using Triagent.Api.Middleware;
using Triagent.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Cryptography;
using Triagent.Api.Tenancy;
using Triagent.Api.Authentication;
using Triagent.Api.Authorization;
using Triagent.Api.Endpoints;
using Triagent.Api.Errors;
using Triagent.Api.Auditing;
using Triagent.Api.Validation;
using FluentValidation;
using Triagent.Application.Tenancy;
using Triagent.Application.Auditing;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Authentication.Allowlisted;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Services.AddSingleton<TriagentTelemetry>();
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
        if (context.HttpContext.Response.Headers.TryGetValue("X-Correlation-Id", out var correlationId))
            context.ProblemDetails.Extensions["correlationId"] = correlationId.ToString();
        if (context.ProblemDetails.Status == StatusCodes.Status404NotFound)
        {
            context.ProblemDetails.Title ??= "Not Found";
            context.ProblemDetails.Detail ??= "The requested resource was not found.";
        }
    };
});
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddValidatorsFromAssemblyContaining<LoginRequestValidator>();
builder.Services.AddScoped(typeof(ValidationEndpointFilter<>));
builder.Services.AddScoped<IAuditLog, AuditLogService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IJobTenantScope, JobTenantScope>();
builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
builder.Services.AddScoped<TenantSaveChangesInterceptor>();
var jwtSettings = JwtAuthSettings.FromConfiguration(builder.Configuration, builder.Environment);
builder.Services.AddSingleton(jwtSettings);
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options => jwtSettings.Configure(options));
builder.Services.AddTriagentAuthorization();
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
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapTriagentEndpoints();

app.Run();

public partial class Program { }
