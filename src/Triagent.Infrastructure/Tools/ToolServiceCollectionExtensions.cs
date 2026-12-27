using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Triagent.Application.Auditing;
using Triagent.Application.Tools;
using Triagent.Infrastructure.Auditing;

namespace Triagent.Infrastructure.Tools;

public static class ToolServiceCollectionExtensions
{
    public static IServiceCollection AddTriagentTools(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IAuditLog, AuditLogService>();
        services.TryAddScoped<IKnowledgeBaseSearch, PostgresKnowledgeBaseSearch>();
        services.TryAddScoped<IToolGateway, ToolGateway>();
        return services;
    }
}
