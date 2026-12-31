using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Infrastructure.Migrations;
using LowCodePlatform.Authorization.Infrastructure.Persistence;
using LowCodePlatform.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.Authorization.Infrastructure.DependencyInjection;

public static class AuthorizationInfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers PostgreSQL-backed authorization directories, policy store and migration runner.
    /// </summary>
    public static IServiceCollection AddAuthorizationInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<PostgresConnectionFactory>();
        services.TryAddScoped<IPrincipalDirectory>(sp =>
            new PostgresPrincipalDirectory(sp.GetRequiredService<PostgresConnectionFactory>()));
        services.TryAddScoped<IAuthorizationPolicyStore>(sp =>
            new PostgresAuthorizationPolicyStore(sp.GetRequiredService<PostgresConnectionFactory>()));
        services.TryAddScoped<IResourcePolicyStore>(sp =>
            new PostgresResourcePolicyStore(sp.GetRequiredService<PostgresConnectionFactory>()));
        services.TryAddScoped<IAuditTrail>(sp =>
            new PostgresAuditTrail(sp.GetRequiredService<PostgresConnectionFactory>()));
        services.TryAddSingleton(sp =>
            new AuthorizationMigrationRunner(sp.GetRequiredService<PostgresConnectionFactory>()));

        return services;
    }
}
