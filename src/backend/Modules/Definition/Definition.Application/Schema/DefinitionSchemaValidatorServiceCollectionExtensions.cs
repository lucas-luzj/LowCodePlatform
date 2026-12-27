using LowCodePlatform.Definition.Application.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.Definition.Application.Schema;

public static class DefinitionSchemaValidatorServiceCollectionExtensions
{
    /// <summary>
    /// Registers the offline JSON Schema validator, locating <c>definitions/schemas/</c>
    /// automatically from the repository root.
    /// </summary>
    public static IServiceCollection AddDefinitionSchemaValidator(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(_ => JsonDefinitionSchemaValidator.CreateDefault());
        services.TryAddSingleton<IDefinitionSchemaValidator>(
            provider => provider.GetRequiredService<JsonDefinitionSchemaValidator>());
        return services;
    }

    /// <summary>
    /// Registers the offline JSON Schema validator with an explicit schemas root directory.
    /// </summary>
    public static IServiceCollection AddDefinitionSchemaValidator(
        this IServiceCollection services,
        string schemasRootPath)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemasRootPath);

        services.TryAddSingleton(_ => new JsonDefinitionSchemaValidator(schemasRootPath));
        services.TryAddSingleton<IDefinitionSchemaValidator>(
            provider => provider.GetRequiredService<JsonDefinitionSchemaValidator>());
        return services;
    }
}
