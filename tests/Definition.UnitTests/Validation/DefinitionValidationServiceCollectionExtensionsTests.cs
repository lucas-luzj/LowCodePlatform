using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Application.Validation;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static LowCodePlatform.Definition.UnitTests.Validation.ValidationTestSupport;

namespace LowCodePlatform.Definition.UnitTests.Validation;

public sealed class DefinitionValidationServiceCollectionExtensionsTests
{
    [Fact]
    public void AddDefinitionSemanticValidators_RegistersValidatorsAndPipeline()
    {
        var services = new FakeServiceCollection();

        var returned = services.AddDefinitionSemanticValidators();

        Assert.Same(services, returned);
        Assert.Equal(9, services.Count);

        var concreteTypes = new[]
        {
            typeof(ApplicationValidator),
            typeof(EntityValidator),
            typeof(FieldValidator),
            typeof(ComputedFieldDefinitionValidator),
            typeof(ReferenceValidator),
            typeof(RelationshipValidator),
            typeof(VersionValidator),
            typeof(DefinitionValidationPipeline)
        };

        foreach (var concreteType in concreteTypes)
        {
            var descriptor = Assert.Single(services, d => d.ServiceType == concreteType);
            Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        }

        var abstraction = Assert.Single(services, d => d.ServiceType == typeof(IDefinitionValidator));
        Assert.Equal(ServiceLifetime.Singleton, abstraction.Lifetime);
        Assert.NotNull(abstraction.ImplementationFactory);
    }

    [Fact]
    public void AddDefinitionSemanticValidators_CalledTwice_DoesNotDuplicateRegistrations()
    {
        var services = new FakeServiceCollection();

        services.AddDefinitionSemanticValidators();
        services.AddDefinitionSemanticValidators();

        Assert.Equal(9, services.Count);
    }

    [Fact]
    public void AddDefinitionSemanticValidators_WithNullServices_ThrowsArgumentNullException()
    {
        IServiceCollection services = null!;

        Assert.Throws<ArgumentNullException>(() => services.AddDefinitionSemanticValidators());
    }

    [Fact]
    public async Task AddDefinitionSemanticValidators_ResolvesPipelineThroughAbstraction()
    {
        var services = new FakeServiceCollection();
        services.AddDefinitionSemanticValidators();
        var provider = new FakeServiceProvider(services);

        var pipeline = Assert.IsType<DefinitionValidationPipeline>(
            provider.GetService(typeof(DefinitionValidationPipeline)));
        var abstraction = Assert.IsAssignableFrom<IDefinitionValidator>(
            provider.GetService(typeof(IDefinitionValidator)));
        Assert.Same(pipeline, abstraction);

        Assert.Equal(7, pipeline.Validators.Count);

        var diagnostics = await abstraction.ValidateAsync(Context(ValidPackage()));
        Assert.Empty(diagnostics);
    }

    private sealed class FakeServiceCollection : List<ServiceDescriptor>, IServiceCollection
    {
    }

    private sealed class FakeServiceProvider : IServiceProvider
    {
        private readonly Dictionary<Type, ServiceDescriptor> _descriptors;
        private readonly Dictionary<Type, object?> _instances = new();

        public FakeServiceProvider(IEnumerable<ServiceDescriptor> descriptors)
        {
            _descriptors = descriptors.ToDictionary(descriptor => descriptor.ServiceType);
        }

        public object? GetService(Type serviceType)
        {
            if (_instances.TryGetValue(serviceType, out var cached))
            {
                return cached;
            }

            if (!_descriptors.TryGetValue(serviceType, out var descriptor))
            {
                return null;
            }

            object? instance;
            if (descriptor.ImplementationFactory is not null)
            {
                instance = descriptor.ImplementationFactory(this);
            }
            else if (descriptor.ImplementationType is not null)
            {
                instance = Activator.CreateInstance(descriptor.ImplementationType);
            }
            else
            {
                instance = descriptor.ImplementationInstance;
            }

            _instances[serviceType] = instance;
            return instance;
        }
    }
}
