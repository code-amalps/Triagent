using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Triagent.Application.Tools;

namespace Triagent.Infrastructure.Tools;

public static class ToolServiceCollectionExtensions
{
    public static IServiceCollection AddTriagentTools(this IServiceCollection services)
    {
        services.TryAddScoped<IKnowledgeBaseSearch, PostgresKnowledgeBaseSearch>();
        services.TryAddScoped<IToolExecutor, ToolExecutor>();
        return services;
    }
}
