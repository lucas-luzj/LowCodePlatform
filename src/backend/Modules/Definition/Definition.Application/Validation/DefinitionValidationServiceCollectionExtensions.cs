using LowCodePlatform.Definition.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.Definition.Application.Validation;

public static class DefinitionValidationServiceCollectionExtensions
{
    /// <summary>
    /// Registers all composable semantic validators and the validation pipeline.
    /// </summary>
    public static IServiceCollection AddDefinitionSemanticValidators(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ApplicationValidator>();
        services.TryAddSingleton<EntityValidator>();
        services.TryAddSingleton<FieldValidator>();
        services.TryAddSingleton<ComputedFieldDefinitionValidator>();
        services.TryAddSingleton<ReferenceValidator>();
        services.TryAddSingleton<RelationshipValidator>();
        services.TryAddSingleton<VersionValidator>();

        services.TryAddSingleton(provider => new DefinitionValidationPipeline(
        [
            provider.GetRequiredService<ApplicationValidator>(),
            provider.GetRequiredService<EntityValidator>(),
            provider.GetRequiredService<FieldValidator>(),
            provider.GetRequiredService<ComputedFieldDefinitionValidator>(),
            provider.GetRequiredService<ReferenceValidator>(),
            provider.GetRequiredService<RelationshipValidator>(),
            provider.GetRequiredService<VersionValidator>()
        ]));

        services.TryAddSingleton<IDefinitionValidator>(
            provider => provider.GetRequiredService<DefinitionValidationPipeline>());

        return services;
    }
}
