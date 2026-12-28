using LowCodePlatform.Infrastructure;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.Query.Infrastructure.DependencyInjection;

public static class QueryInfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers the PostgreSQL-backed query executor.
    /// </summary>
    public static IServiceCollection AddQueryInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<PostgresConnectionFactory>();
        services.TryAddScoped<IQueryExecutor>(sp =>
            new PostgresQueryExecutor(
                sp.GetRequiredService<PostgresConnectionFactory>(),
                sp.GetRequiredService<IQueryCursorProtector>()));

        return services;
    }
}
