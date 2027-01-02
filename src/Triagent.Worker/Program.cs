using Triagent.Worker;
using Microsoft.EntityFrameworkCore;
using Triagent.Application.Connectors;
using Triagent.Application.Jobs;
using Triagent.Application.Tenancy;
using Triagent.Infrastructure.Connectors;
using Triagent.Infrastructure.Jobs;
using Triagent.Infrastructure.Llm;
using Triagent.Infrastructure.Orchestration;
using Triagent.Infrastructure.Persistence;
using Triagent.Infrastructure.Resilience;
using Triagent.Infrastructure.Telemetry;
using Triagent.Infrastructure.Tools;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<TriagentTelemetry>();
var connectionString = builder.Configuration.GetConnectionString("Triagent")
    ?? throw new InvalidOperationException("ConnectionStrings:Triagent must be configured.");
builder.Services.AddScoped<IJobTenantScope, JobTenantScope>();
builder.Services.AddScoped<ITenantContext, WorkerTenantContext>();
builder.Services.AddScoped<TenantSaveChangesInterceptor>();
builder.Services.AddDbContext<TriagentDbContext>((services, options) => options.UseNpgsql(connectionString)
    .AddInterceptors(services.GetRequiredService<TenantSaveChangesInterceptor>()));
builder.Services.AddScoped<IJobQueue, PostgresJobQueue>();
builder.Services.AddSingleton<IRetryDelayProvider, ExponentialRetryDelayProvider>();
builder.Services.AddScoped<IJobProcessor, JobProcessor>();
builder.Services.AddSingleton<IConnectorDnsResolver, SystemConnectorDnsResolver>();
builder.Services.AddSingleton<ConnectorAddressGuard>();
var resilienceOptions = new ResilienceOptions();
builder.Configuration.GetSection(ResilienceOptions.SectionName).Bind(resilienceOptions);
builder.Services.AddSingleton(resilienceOptions);
builder.Services.AddSingleton<IConnectorFactory, ConnectorClientFactory>();
builder.Services.AddTriagentTools();
builder.Services.AddTriagentLlm(builder.Configuration);
builder.Services.AddScoped<Triagent.Application.Orchestration.IExecutionEventPublisher,
    Triagent.Infrastructure.Orchestration.PgNotifyExecutionEventPublisher>();
builder.Services.AddTriagentOrchestration(builder.Configuration);
builder.Services.AddSingleton(WorkerLeasePolicy.FromConfiguration(builder.Configuration));
builder.Services.AddScoped<IJobHandler, RunExecutionJobHandler>();
builder.Services.AddScoped<IJobHandler, ResumeExecutionJobHandler>();
builder.Services.AddScoped<IJobHandler, ExpireApprovalsJobHandler>();
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<ApprovalExpiryScheduler>();

var host = builder.Build();
host.Run();
