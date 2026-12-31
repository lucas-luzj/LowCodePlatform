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

        services.TryAddSingleton<IFieldMasker, DefaultFieldMasker>();
        services.TryAddSingleton<IRecordAuthorizationEvaluator, DefaultRecordAuthorizationEvaluator>();
        services.TryAddSingleton<IFieldAccessEvaluator, DefaultFieldAccessEvaluator>();
        // Application-level resource authorization is fail-closed until the policy model is
        // approved (DEC-D6-02 / D6-S1B-2); see FailClosedApplicationAccessEvaluator.
        services.TryAddSingleton<IApplicationAccessEvaluator, FailClosedApplicationAccessEvaluator>();
        // The PDP reads policies/principals through scoped stores (e.g. PostgresAuthorizationPolicyStore),
        // so it must share the request scope instead of being a singleton captive dependency.
        services.TryAddScoped<IAuthorizationPdp, DefaultAuthorizationPdp>();
        return services;
    }
}
