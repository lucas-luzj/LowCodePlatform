using LowCodePlatform.Infrastructure;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Infrastructure.Bep;
using LowCodePlatform.Operation.Infrastructure.Persistence;
using LowCodePlatform.Operation.Infrastructure.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.Operation.Infrastructure.DependencyInjection;

public static class OperationInfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers the PostgreSQL-backed operation definition repository and single-transaction
    /// runner. Uses TryAdd so tests can override registrations.
    /// </summary>
    public static IServiceCollection AddOperationInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<PostgresConnectionFactory>();
        services.TryAddScoped<IOperationDefinitionRepository>(sp =>
            new PostgresOperationDefinitionRepository(sp.GetRequiredService<PostgresConnectionFactory>()));
        services.TryAddSingleton<IWorkflowTaskInputProtector>(sp =>
            new AesGcmWorkflowTaskInputProtector(
                sp.GetRequiredService<IConfiguration>()["WorkflowTaskInputEncryption:Key"]));
        services.TryAddScoped<IOperationTransactionRunner>(sp =>
            new PostgresOperationTransactionRunner(sp.GetRequiredService<PostgresConnectionFactory>()));
        services.TryAddScoped<IOperationSequenceStepReceiptRepository>(sp =>
            new PostgresOperationSequenceStepReceiptRepository(sp.GetRequiredService<PostgresConnectionFactory>()));
        services.TryAddScoped<IOperationAuditStore>(sp =>
            new PostgresOperationAuditStore(sp.GetRequiredService<PostgresConnectionFactory>()));
        services.TryAddScoped(sp => new PostgresOutboxDispatcher(
            sp.GetRequiredService<PostgresConnectionFactory>(),
            sp.GetRequiredService<IOutboxDeliveryHandler>(),
            sp.GetRequiredService<TimeProvider>()));
        services.TryAddScoped<IOutboxDispatcher>(sp => sp.GetRequiredService<PostgresOutboxDispatcher>());
        services.TryAddScoped<IOperationOutboxStore>(sp => sp.GetRequiredService<PostgresOutboxDispatcher>());
        services.TryAddScoped(sp => new PostgresBepStore(sp.GetRequiredService<PostgresConnectionFactory>()));
        services.TryAddScoped<IBepDefinitionRepository>(sp => sp.GetRequiredService<PostgresBepStore>());
        services.TryAddScoped<IBepExecutionStore>(sp => sp.GetRequiredService<PostgresBepStore>());

        return services;
    }
}
