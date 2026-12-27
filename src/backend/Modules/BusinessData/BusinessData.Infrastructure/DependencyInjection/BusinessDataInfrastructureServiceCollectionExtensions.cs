using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Application.Services;
using LowCodePlatform.BusinessData.Infrastructure.Indexing;
using LowCodePlatform.BusinessData.Infrastructure.Persistence;
using LowCodePlatform.BusinessData.Infrastructure.Repositories;
using LowCodePlatform.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.BusinessData.Infrastructure.DependencyInjection;

public static class BusinessDataInfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers PostgreSQL-backed BusinessData repositories and the transaction manager.
    /// </summary>
    public static IServiceCollection AddBusinessDataInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<PostgresConnectionFactory>();
        services.TryAddScoped<IDefinitionIdentityLookup, PostgresDefinitionIdentityLookup>();
        services.TryAddScoped<IBusinessTransactionManager, PostgresBusinessTransactionManager>();
        services.TryAddScoped<IStorageMappingRepository, PostgresStorageMappingRepository>();
        services.TryAddScoped<IBusinessRecordRepository, PostgresBusinessRecordRepository>();
        services.TryAddScoped<IRecordRelationRepository, PostgresRecordRelationRepository>();
        services.TryAddScoped<IStorageIndexRepository, PostgresStorageIndexRepository>();
        services.TryAddScoped<IStorageIndexCompiler, PostgresStorageIndexCompiler>();

        return services;
    }
}
