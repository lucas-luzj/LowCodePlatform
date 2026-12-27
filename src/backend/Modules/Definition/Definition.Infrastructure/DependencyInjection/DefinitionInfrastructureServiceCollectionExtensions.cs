using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Infrastructure.Hashing;
using LowCodePlatform.Definition.Infrastructure.Persistence;
using LowCodePlatform.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.Definition.Infrastructure;

public static class DefinitionInfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddDefinitionInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<PostgresConnectionFactory>();
        services.TryAddSingleton<ICanonicalJsonHasher, CanonicalJsonHasher>();
        services.TryAddSingleton<DatabaseMigrationRunner>();
        services.TryAddScoped<IApplicationRepository, PostgresApplicationRepository>();
        services.TryAddScoped<IDefinitionRepository, PostgresDefinitionRepository>();

        return services;
    }
}
