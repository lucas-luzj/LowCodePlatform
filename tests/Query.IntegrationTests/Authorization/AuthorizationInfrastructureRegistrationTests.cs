using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.DependencyInjection;
using LowCodePlatform.Authorization.Infrastructure.DependencyInjection;
using LowCodePlatform.Authorization.Infrastructure.Migrations;
using LowCodePlatform.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Authorization;

public sealed class AuthorizationInfrastructureRegistrationTests
{
    [Fact]
    public void AddAuthorizationInfrastructure_RegistersDirectoryPolicyStoreAndMigrationRunner()
    {
        var services = new ServiceCollection();

        services.AddAuthorizationApplication();
        services.AddAuthorizationInfrastructure();

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IComputedFieldAuthorizationEvaluator)
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IComputedFieldAuthorizationCache)
            && descriptor.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IPrincipalDirectory)
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IAuthorizationPolicyStore)
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IResourcePolicyStore)
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(PostgresConnectionFactory)
            && descriptor.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(AuthorizationMigrationRunner)
            && descriptor.Lifetime == ServiceLifetime.Singleton);
    }
}
