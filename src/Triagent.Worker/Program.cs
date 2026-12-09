using Triagent.Worker;
using Triagent.Infrastructure.Telemetry;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<TriagentTelemetry>();
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
