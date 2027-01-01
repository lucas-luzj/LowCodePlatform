using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LowCodePlatform.Authorization.Application.DependencyInjection;

public static class AuthorizationApplicationServiceCollectionExtensions
{
    /// <summary>
    /// Registers the authorization application services: <see cref="IFieldMasker"/> and
    /// <see cref="IAuthorizationPdp"/>. Policy store and principal directory are registered by the
    /// infrastructure layer (e.g. <c>AddAuthorizationInfrastructure()</c>).
    /// </summary>
    public static IServiceCollection AddAuthorizationApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services.TryAddSingleton<IFieldMasker, DefaultFieldMasker>();
        services.TryAddSingleton<IRecordAuthorizationEvaluator, DefaultRecordAuthorizationEvaluator>();
        services.TryAddSingleton<IFieldAccessEvaluator, DefaultFieldAccessEvaluator>();
        services.TryAddSingleton<IResourceAuthorizationCache, ResourceAuthorizationCache>();
        services.TryAddSingleton<IComputedFieldAuthorizationCache, ComputedFieldAuthorizationCache>();
        services.TryAddScoped<IComputedFieldAuthorizationEvaluator, ComputedFieldAuthorizationEvaluator>();
        // Unified resource authorization (A3) replaces the fail-closed placeholder and shares the
        // request scope because policy stores are scoped dependencies.
        services.TryAddScoped<IApplicationAccessEvaluator, ResourceApplicationAccessEvaluator>();
        // The PDP reads policies/principals through scoped stores (e.g. PostgresAuthorizationPolicyStore),
        // so it must share the request scope instead of being a singleton captive dependency.
        services.TryAddScoped<IAuthorizationPdp, DefaultAuthorizationPdp>();
        services.TryAddScoped<IResourceAuthorizationPdp>(sp =>
            new DefaultResourceAuthorizationPdp(
                sp.GetRequiredService<IResourcePolicyStore>(),
                sp.GetService<IAuditTrail>()));
        services.TryAddScoped<IAuthorizationService, DefaultAuthorizationService>();
        services.TryAddScoped<IResourcePolicyManagementService, ResourcePolicyManagementService>();
        return services;
    }
}
