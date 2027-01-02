using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Application.Aggregation;
using LowCodePlatform.Query.Application.Compilation;
using LowCodePlatform.Query.Application.Schema;
using LowCodePlatform.Query.Application.Services;
using LowCodePlatform.Query.Application.Validation;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Functions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.Query.Application.DependencyInjection;

public static class QueryApplicationServiceCollectionExtensions
{
    /// <summary>
    /// Registers the BQM application services: schema validator, semantic validator,
    /// SQL compilers and the query runtime. The <see cref="IQueryExecutor"/> implementation
    /// is supplied by the infrastructure layer (<c>AddQueryInfrastructure()</c>); the field
    /// masker and PDP come from the authorization application layer.
    /// </summary>
    public static IServiceCollection AddQueryApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IBqmSchemaValidator>(_ => JsonBqmSchemaValidator.CreateDefault());
        services.TryAddSingleton<IRecordScopeSqlCompiler, RecordScopeSqlCompiler>();
        services.TryAddSingleton<IQuerySqlCompiler>(sp =>
            new QuerySqlCompiler(
                sp.GetRequiredService<IRecordScopeSqlCompiler>(),
                sp.GetRequiredService<IQueryCursorProtector>()));
        services.TryAddSingleton<IAggregateSqlCompiler>(sp =>
            new AggregateSqlCompiler(sp.GetRequiredService<IRecordScopeSqlCompiler>()));
        services.TryAddScoped<IQueryValidator, QueryValidator>();
        services.TryAddScoped<IQueryRuntime, QueryRuntime>();
        services.TryAddSingleton<IExpressionFunctionRegistry>(_ =>
            JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault());
        services.TryAddScoped<ComputedFieldDisplayProjector>();

        return services;
    }
}
