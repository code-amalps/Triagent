using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Triagent.Application.Auditing;
using Triagent.Application.Orchestration;
using Triagent.Infrastructure.Auditing;

namespace Triagent.Infrastructure.Orchestration;

public static class OrchestrationServiceCollectionExtensions
{
    public static IServiceCollection AddTriagentOrchestration(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new OrchestrationOptions();
        configuration.GetSection(OrchestrationOptions.SectionName).Bind(options);
        ValidateOptions(options);

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IAuditLog, AuditLogService>();
        services.TryAddSingleton<IExecutionEventPublisher>(NoOpExecutionEventPublisher.Instance);
        services.TryAddScoped<IExecutionPreparer, ExecutionPreparer>();
        services.TryAddScoped<IExecutionOrchestrator, ExecutionOrchestrator>();
        return services;
    }

    private static void ValidateOptions(OrchestrationOptions options)
    {
        if (options.MaxLlmCallsPerExecution is < 1 or > OrchestrationLimits.MaxLlmCallsPerExecution)
            throw new InvalidOperationException(
                $"Limits:MaxLlmCallsPerExecution must be between 1 and {OrchestrationLimits.MaxLlmCallsPerExecution}.");
        if (options.MaxTokensPerExecution <= 0)
            throw new InvalidOperationException("Limits:MaxTokensPerExecution must be positive.");
        if (options.MaxExecutionSeconds <= 0)
            throw new InvalidOperationException("Limits:MaxExecutionSeconds must be positive.");
        if (options.MaxActionsPerExecution is < 1 or > OrchestrationLimits.MaxActionsPerExecution)
            throw new InvalidOperationException(
                $"Limits:MaxActionsPerExecution must be between 1 and {OrchestrationLimits.MaxActionsPerExecution}.");
    }
}
