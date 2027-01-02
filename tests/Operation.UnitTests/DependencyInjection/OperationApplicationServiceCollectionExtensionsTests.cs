using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Application.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.DependencyInjection;

public sealed class OperationApplicationServiceCollectionExtensionsTests
{
    [Fact]
    public void AddOperationApplication_AlwaysUsesCompositeOutboxRouter()
    {
        var services = new ServiceCollection();
        services.AddScoped<IOutboxDeliveryHandler, NoOpOutboxDeliveryHandler>();

        services.AddOperationApplication();

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(IOutboxDeliveryHandler));
        Assert.Equal(typeof(CompositeOutboxDeliveryHandler), descriptor.ImplementationType);
    }
}
