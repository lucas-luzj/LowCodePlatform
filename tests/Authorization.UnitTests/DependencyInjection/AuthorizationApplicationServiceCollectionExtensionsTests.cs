using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.DependencyInjection;
using LowCodePlatform.Authorization.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.DependencyInjection;

public sealed class AuthorizationApplicationServiceCollectionExtensionsTests
{
    [Fact]
    public void AddAuthorizationApplication_RegistersMaskerAsSingletonAndPdpAsScoped()
    {
        var services = new FakeServiceCollection();

        var returned = services.AddAuthorizationApplication();

        Assert.Same(services, returned);
        Assert.Equal(5, services.Count);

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
        Assert.Equal(ServiceLifetime.Singleton, applicationAccess.Lifetime);
        Assert.Equal(typeof(FailClosedApplicationAccessEvaluator), applicationAccess.ImplementationType);
    }

    [Fact]
    public void AddAuthorizationApplication_CalledTwice_DoesNotDuplicateRegistrations()
    {
        var services = new FakeServiceCollection();

        services.AddAuthorizationApplication();
        services.AddAuthorizationApplication();

        Assert.Equal(5, services.Count);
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
