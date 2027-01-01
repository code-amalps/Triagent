using Triagent.Api.Middleware;
using Triagent.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Cryptography;
using System.Reflection;
using Scalar.AspNetCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.OpenApi;
using Triagent.Api.Tenancy;
using Triagent.Api.Authentication;
using Triagent.Api.Authorization;
using Triagent.Api.Endpoints;
using Triagent.Api.Jobs;
using Triagent.Api.Realtime;
using Triagent.Api.Resources;
using Triagent.Api.Errors;
using Triagent.Api.Auditing;
using Triagent.Api.Validation;
using FluentValidation;
using Triagent.Application.Tenancy;
using Triagent.Application.Auditing;
using Triagent.Application.Connectors;
using Triagent.Application.Jobs;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Auditing;
using Triagent.Infrastructure.Jobs;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Resilience;
using Triagent.Infrastructure.Authentication.Allowlisted;
using Triagent.Infrastructure.Seeding;
using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Tools;

var builder = WebApplication.CreateBuilder(args);
var isOpenApiGeneration = Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";
if (isOpenApiGeneration) builder.Environment.EnvironmentName = Environments.Development;
if (isOpenApiGeneration) builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddOpenApi(options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Components ??= new OpenApiComponents();
    document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
    document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Supply the access token as a Bearer token."
    };
    return Task.CompletedTask;
}));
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
if (!isOpenApiGeneration) builder.Services.AddConnectorCredentialProtection(builder.Configuration);
else builder.Services.AddSingleton<IConnectorCredentialProtector>(_ => new AesGcmConnectorCredentialProtector(Convert.ToBase64String(new byte[32])));
builder.Services.AddSingleton<IConnectorDnsResolver, SystemConnectorDnsResolver>();
builder.Services.AddSingleton<ConnectorAddressGuard>();
var resilienceOptions = new ResilienceOptions();
builder.Configuration.GetSection(ResilienceOptions.SectionName).Bind(resilienceOptions);
builder.Services.AddSingleton(resilienceOptions);
builder.Services.AddSingleton<IConnectorFactory, ConnectorClientFactory>();
builder.Services.AddTriagentTools();
builder.Services.AddSignalR();
builder.Services.AddScoped<IJobQueue, PostgresJobQueue>();
builder.Services.AddSingleton<IRetryDelayProvider, ExponentialRetryDelayProvider>();
builder.Services.AddScoped<IIntakeRunScheduler, DurableIntakeRunScheduler>();
builder.Services.AddSingleton<IExecutionEventPublisher, SignalRExecutionEventPublisher>();
builder.Services.AddScoped<IExecutionPreparer, ExecutionPreparer>();
if (!isOpenApiGeneration) builder.Services.AddHostedService<ExecutionHubNotificationRelay>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IJobTenantScope, JobTenantScope>();
builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
builder.Services.AddScoped<TenantSaveChangesInterceptor>();
var jwtSettings = JwtAuthSettings.FromConfiguration(builder.Configuration, builder.Environment);
builder.Services.AddSingleton(jwtSettings);
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        jwtSettings.Configure(options);
        options.Events = ExecutionHubAuthentication.PrependTo(options.Events);
    });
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
var passwordHasher = new PasswordHasher<User>();
builder.Services.AddSingleton<IPasswordHasher<User>>(passwordHasher);
if (jwtSettings.UsesDevelopmentIssuer)
{
    var dummyPasswordHash = passwordHasher.HashPassword(new User(), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    builder.Services.AddSingleton(dummyPasswordHash);
    builder.Services.AddScoped<AuthenticationUserStore>();
    builder.Services.AddScoped<DevJwtTokenIssuer>();
}
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<DemoDataSeeder>();
if (isOpenApiGeneration)
{
    builder.Services.AddScoped<TriagentDbContext>(_ => throw new NotSupportedException("OpenAPI generation does not access the database."));
}
else
{
    var connectionString = builder.Configuration.GetConnectionString("Triagent")
        ?? throw new InvalidOperationException("ConnectionStrings:Triagent must be configured.");
    builder.Services.AddDbContext<TriagentDbContext>((serviceProvider, options) =>
        options.UseNpgsql(connectionString)
            .AddInterceptors(serviceProvider.GetRequiredService<TenantSaveChangesInterceptor>()));
}
var app = builder.Build();

if (!isOpenApiGeneration && (args.Contains("migrate", StringComparer.OrdinalIgnoreCase) || app.Environment.IsDevelopment()))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<TriagentDbContext>();
    await db.Database.MigrateAsync();
    if (args.Contains("migrate", StringComparer.OrdinalIgnoreCase)) return;
}

if (!isOpenApiGeneration && app.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Seed:DemoData"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<DemoDataSeeder>().SeedAsync();
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapTriagentEndpoints();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference(options => options.WithTitle("Triagent API").DisableDefaultFonts()).AllowAnonymous();
}

app.Run();

public partial class Program { }
