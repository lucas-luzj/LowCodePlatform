using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Application.Mapping;
using LowCodePlatform.BusinessData.Application.Services;
using LowCodePlatform.BusinessData.Application.Validation;
using LowCodePlatform.Definition.Domain.FieldTypes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.BusinessData.Application.DependencyInjection;

public static class BusinessDataApplicationServiceCollectionExtensions
{
    /// <summary>
    /// Registers the BusinessData application services: mapping compiler, value validator,
    /// identity/mapping resolvers and the CRUD runtime. Persistence abstractions are supplied by
    /// <c>AddBusinessDataInfrastructure()</c>.
    /// </summary>
    public static IServiceCollection AddBusinessDataApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton<IFieldTypeRegistry>(_ => DefaultFieldTypeRegistry.Create());
        services.TryAddSingleton<IStorageMappingCompiler, StorageMappingCompiler>();
        services.TryAddSingleton<IBusinessValueValidator, BusinessValueValidator>();
        services.TryAddScoped<IRecordIdentityResolver, RecordIdentityResolver>();
        services.TryAddScoped<IStorageMappingResolver, StorageMappingResolver>();
        services.TryAddScoped<BusinessDataRuntime>();
        services.TryAddScoped<IBusinessDataRuntime>(provider => provider.GetRequiredService<BusinessDataRuntime>());
        services.TryAddScoped<IBusinessDataWritePort>(provider => provider.GetRequiredService<BusinessDataRuntime>());

        return services;
    }
}
