using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Application.Schema;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.Schema;

public sealed class DefinitionSchemaValidatorServiceCollectionExtensionsTests
{
    [Fact]
    public void AddDefinitionSchemaValidator_RegistersSingletonValidator()
    {
        var services = new FakeServiceCollection();

        var returned = services.AddDefinitionSchemaValidator();

        Assert.Same(services, returned);
        Assert.Equal(2, services.Count);

        var concrete = Assert.Single(services, d => d.ServiceType == typeof(JsonDefinitionSchemaValidator));
        Assert.Equal(ServiceLifetime.Singleton, concrete.Lifetime);
        Assert.NotNull(concrete.ImplementationFactory);

        var abstraction = Assert.Single(services, d => d.ServiceType == typeof(IDefinitionSchemaValidator));
        Assert.Equal(ServiceLifetime.Singleton, abstraction.Lifetime);
        Assert.NotNull(abstraction.ImplementationFactory);

        var validator = Assert.IsType<JsonDefinitionSchemaValidator>(concrete.ImplementationFactory!(null!));
        Assert.True(Path.IsPathRooted(validator.SchemasRootPath));
    }

    [Fact]
    public void AddDefinitionSchemaValidator_WithSchemasRootPath_RegistersValidatorForThatPath()
    {
        var schemasRoot = Path.Combine(JsonDefinitionSchemaValidator.FindRepositoryRoot(), "definitions", "schemas");
        var services = new FakeServiceCollection();

        services.AddDefinitionSchemaValidator(schemasRoot);

        var concrete = Assert.Single(services, d => d.ServiceType == typeof(JsonDefinitionSchemaValidator));
        var validator = Assert.IsType<JsonDefinitionSchemaValidator>(concrete.ImplementationFactory!(null!));
        Assert.Equal(Path.GetFullPath(schemasRoot), validator.SchemasRootPath);
    }

    [Fact]
    public void AddDefinitionSchemaValidator_CalledTwice_DoesNotDuplicateRegistrations()
    {
        var services = new FakeServiceCollection();

        services.AddDefinitionSchemaValidator();
        services.AddDefinitionSchemaValidator();

        Assert.Equal(2, services.Count);
    }

    [Fact]
    public void AddDefinitionSchemaValidator_WithNullServices_ThrowsArgumentNullException()
    {
        IServiceCollection services = null!;

        Assert.Throws<ArgumentNullException>(() => services.AddDefinitionSchemaValidator());
        Assert.Throws<ArgumentNullException>(() => services.AddDefinitionSchemaValidator("definitions/schemas"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AddDefinitionSchemaValidator_WithEmptySchemasRootPath_ThrowsArgumentException(string schemasRootPath)
    {
        var services = new FakeServiceCollection();

        Assert.Throws<ArgumentException>(() => services.AddDefinitionSchemaValidator(schemasRootPath));
    }

    private sealed class FakeServiceCollection : List<ServiceDescriptor>, IServiceCollection
    {
    }
}
