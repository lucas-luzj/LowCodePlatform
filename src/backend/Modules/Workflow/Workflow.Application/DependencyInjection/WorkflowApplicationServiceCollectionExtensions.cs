using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Workflow.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.Workflow.Application.DependencyInjection;

public static class WorkflowApplicationServiceCollectionExtensions
{
    /// <summary>
    /// Registers the workflow runtime. Persistence abstractions are supplied by
    /// <c>AddWorkflowInfrastructure()</c>; Operation/Authorization services come from their own
    /// modules. Uses TryAdd so tests can override registrations (for example IOperationRuntime).
    /// </summary>
    public static IServiceCollection AddWorkflowApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services.TryAddSingleton<IWorkflowEventFaultInjector, NoopWorkflowEventFaultInjector>();
        services.TryAddScoped<IWorkflowRuntime, WorkflowRuntime>();
        services.TryAddScoped<IWorkflowActionPort, WorkflowActionPort>();
        services.TryAddScoped<IWorkflowTaskResultProjector, WorkflowTaskResultProjector>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IOutboxEventTypeHandler, WorkflowOutboxEventHandler>());

        return services;
    }
}
