using LowCodePlatform.Infrastructure;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.Workflow.Infrastructure.DependencyInjection;

public static class WorkflowInfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers PostgreSQL-backed workflow definition repository and runtime store. Uses TryAdd
    /// so tests can override registrations.
    /// </summary>
    public static IServiceCollection AddWorkflowInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<PostgresConnectionFactory>();
        services.TryAddScoped<IWorkflowDefinitionRepository>(sp =>
            new PostgresWorkflowDefinitionRepository(sp.GetRequiredService<PostgresConnectionFactory>()));
        services.TryAddScoped<IWorkflowStore>(sp =>
            new PostgresWorkflowStore(sp.GetRequiredService<PostgresConnectionFactory>()));

        return services;
    }
}
