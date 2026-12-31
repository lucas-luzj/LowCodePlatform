using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.DependencyInjection;
using LowCodePlatform.Authorization.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.DependencyInjection;

public sealed class AuthorizationApplicationServiceCollectionExtensionsTests
{
    [Fact]
    public void AddAuthorizationApplication_RegistersExpectedServicesAndLifetimes()
    {
        var services = new FakeServiceCollection();

        var returned = services.AddAuthorizationApplication();

        Assert.Same(services, returned);
        // Includes TimeProvider for cache expiration plus the 4 approved A3 resource
        // authorization services (cache, PDP, authorization service, and policy management).
        Assert.Equal(10, services.Count);

        var timeProvider = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(TimeProvider));
        Assert.Equal(ServiceLifetime.Singleton, timeProvider.Lifetime);
        Assert.NotNull(timeProvider.ImplementationFactory);

        var masker = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IFieldMasker));
        Assert.Equal(ServiceLifetime.Singleton, masker.Lifetime);
        Assert.Equal(typeof(DefaultFieldMasker), masker.ImplementationType);

        var evaluator = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IRecordAuthorizationEvaluator));
        Assert.Equal(ServiceLifetime.Singleton, evaluator.Lifetime);
        Assert.Equal(typeof(DefaultRecordAuthorizationEvaluator), evaluator.ImplementationType);

        var pdp = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IAuthorizationPdp));
        Assert.Equal(ServiceLifetime.Scoped, pdp.Lifetime);
        Assert.Equal(typeof(DefaultAuthorizationPdp), pdp.ImplementationType);

        var fieldAccess = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IFieldAccessEvaluator));
        Assert.Equal(ServiceLifetime.Singleton, fieldAccess.Lifetime);
        Assert.Equal(typeof(DefaultFieldAccessEvaluator), fieldAccess.ImplementationType);

        var applicationAccess = Assert.Single(
            services,
            descriptor => descriptor.ServiceType == typeof(IApplicationAccessEvaluator));
        Assert.Equal(ServiceLifetime.Scoped, applicationAccess.Lifetime);
        Assert.Equal(typeof(ResourceApplicationAccessEvaluator), applicationAccess.ImplementationType);

        var cache = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IResourceAuthorizationCache));
        Assert.Equal(ServiceLifetime.Singleton, cache.Lifetime);
        Assert.Equal(typeof(ResourceAuthorizationCache), cache.ImplementationType);

        var resourcePdp = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IResourceAuthorizationPdp));
        Assert.Equal(ServiceLifetime.Scoped, resourcePdp.Lifetime);
        Assert.NotNull(resourcePdp.ImplementationFactory);

        var authService = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IAuthorizationService));
        Assert.Equal(ServiceLifetime.Scoped, authService.Lifetime);
        Assert.Equal(typeof(DefaultAuthorizationService), authService.ImplementationType);

        var policyManagement = Assert.Single(
            services,
            descriptor => descriptor.ServiceType == typeof(IResourcePolicyManagementService));
        Assert.Equal(ServiceLifetime.Scoped, policyManagement.Lifetime);
        Assert.Equal(typeof(ResourcePolicyManagementService), policyManagement.ImplementationType);
    }

    [Fact]
    public void AddAuthorizationApplication_CalledTwice_DoesNotDuplicateRegistrations()
    {
        var services = new FakeServiceCollection();

        services.AddAuthorizationApplication();
        services.AddAuthorizationApplication();

        Assert.Equal(10, services.Count);
    }

    [Fact]
    public void AddAuthorizationApplication_WithNullServices_ThrowsArgumentNullException()
    {
        IServiceCollection services = null!;

        Assert.Throws<ArgumentNullException>(() => services.AddAuthorizationApplication());
    }

    private sealed class FakeServiceCollection : List<ServiceDescriptor>, IServiceCollection
    {
    }
}
