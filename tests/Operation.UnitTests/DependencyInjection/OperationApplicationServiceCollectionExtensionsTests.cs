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

        using var provider = services.BuildServiceProvider();
        var handlers = provider.GetServices<IOutboxDeliveryHandler>().ToArray();

        Assert.IsType<CompositeOutboxDeliveryHandler>(Assert.Single(handlers));
    }
}
