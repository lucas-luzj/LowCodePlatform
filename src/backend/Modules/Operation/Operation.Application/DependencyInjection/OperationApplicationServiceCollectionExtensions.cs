using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Application.Bep;
using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.Application.Validation;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Functions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.Operation.Application.DependencyInjection;

public static class OperationApplicationServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Operation application services: definition validator, runtime, the
    /// default no-op fault injector and the mandatory event-type outbox router. Persistence abstractions are supplied by
    /// <c>AddOperationInfrastructure()</c>; authorization/BusinessData services come from their
    /// own modules.
    /// </summary>
    public static IServiceCollection AddOperationApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services.TryAddSingleton<IExpressionFunctionRegistry>(_ => JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault());
        services.TryAddSingleton(_ => OperationDefinitionValidator.CreateDefault());
        services.TryAddSingleton<OperationReplayOutputProjector>();
        services.TryAddScoped<OperationSequenceDefinitionResolver>();
        services.TryAddScoped<OperationSequenceExecutionService>();
        services.TryAddScoped<IWorkflowTaskInputAuthorizationPort, WorkflowTaskInputAuthorizationPort>();
        services.TryAddSingleton<IOperationFaultInjector, NoOpOperationFaultInjector>();
        // The event-type router is a security boundary: do not allow an earlier module registration
        // (including a legacy no-op handler) to bypass required consumer routing.
        services.RemoveAll<IOutboxDeliveryHandler>();
        services.AddScoped<IOutboxDeliveryHandler, CompositeOutboxDeliveryHandler>();
        services.TryAddScoped<IOperationRuntime, OperationRuntime>();
        services.TryAddScoped<IBepRuntime, BepRuntime>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IOutboxEventTypeHandler, BusinessActionOutboxEventHandler>());

        return services;
    }
}
