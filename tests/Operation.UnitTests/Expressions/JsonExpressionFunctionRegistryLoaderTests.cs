using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Functions;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Application.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Expressions;

public sealed class JsonExpressionFunctionRegistryLoaderTests
{
    [Fact]
    public void Load_ParsesFrozenRegistryAndPreservesFunctionMetadata()
    {
        const string json = """
        {
          "schema_version": "1.0.0",
          "registry_version": 3,
          "functions": [
            {
              "name": "round",
              "version": 2,
              "signature": {
                "parameters": [
                  { "name": "value", "type": "decimal" },
                  { "name": "scale", "type": "integer", "optional": true }
                ],
                "return_type": "decimal"
              },
              "deterministic": true,
              "null_semantics": "propagate",
              "mode_allowlist": ["display", "business"],
              "introduced_in": "2.1.0",
              "deprecated_in": "3.0.0",
              "description": "Round a decimal value."
            }
          ]
        }
        """;

        var registry = JsonExpressionFunctionRegistryLoader.Load(json);

        Assert.Equal(3, registry.RegistryVersion);
        var function = Assert.Single(registry.GetAll());
        Assert.Equal("round", function.Name);
        Assert.Equal(2, function.Version);
        Assert.Equal(ExpressionValueKind.Decimal, function.ReturnType.Kind);
        Assert.Equal(2, function.Parameters.Count);
        Assert.True(function.Parameters[1].Optional);
        Assert.Equal(ExpressionNullSemantics.Propagate, function.NullSemantics);
        Assert.Contains(ComputedFieldMode.Display, function.ModeAllowlist);
        Assert.Contains(ComputedFieldMode.Business, function.ModeAllowlist);
        Assert.Equal("3.0.0", function.DeprecatedIn);
    }

    [Theory]
    [InlineData("""{"schema_version":"1.0.0","registry_version":1,"functions":[]}""")]
    [InlineData("""{"schema_version":"1.0.0","registry_version":1,"functions":[],"unexpected":true}""")]
    [InlineData("""{"schema_version":"1.0.0","registry_version":1,"registry_version":2,"functions":[]}""")]
    [InlineData("""{"schema_version":"1.0.0","registry_version":1,"functions":[{"name":"now","version":1,"signature":{"parameters":[],"return_type":"datetime"},"deterministic":false,"null_semantics":"propagate","mode_allowlist":["display"],"introduced_in":"2.0.0"}]}""")]
    [InlineData("""{"schema_version":"1.0.0","registry_version":1,"functions":[{"name":"x","version":1,"signature":{"parameters":[],"return_type":"string"},"deterministic":true,"null_semantics":"propagate","mode_allowlist":["preview"],"introduced_in":"2.0.0"}]}""")]
    [InlineData("""{"schema_version":"1.0.0","registry_version":1,"functions":[{"name":"x","version":1,"signature":{"parameters":[],"return_type":"string"},"deterministic":true,"null_semantics":"propagate","mode_allowlist":["display","display"],"introduced_in":"2.0.0"}]}""")]
    public void Load_RejectsInvalidOrAmbiguousRegistryArtifacts(string json)
    {
        Assert.Throws<ArgumentException>(() => JsonExpressionFunctionRegistryLoader.Load(json));
    }

    [Fact]
    public void Load_ParsesCheckedInVersionedRegistryArtifact()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(
                directory.FullName,
                "definitions",
                "registries",
                "computation",
                "function-registry.1.0.0.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var path = Path.Combine(
            directory!.FullName,
            "definitions",
            "registries",
            "computation",
            "function-registry.1.0.0.json");

        var registry = JsonExpressionFunctionRegistryLoader.Load(File.ReadAllText(path));

        Assert.Equal(1, registry.RegistryVersion);
        Assert.Equal(
            new[]
            {
                "abs", "ceil", "coalesce", "contains", "ends_with", "floor", "len",
                "lower", "max", "min", "round", "starts_with", "trim", "trunc", "upper"
            },
            registry.GetAll().Select(function => function.Name));
    }

    [Fact]
    public void LoadEmbeddedDefault_UsesThePinnedVersionedArtifact()
    {
        var registry = JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault();

        Assert.Equal(1, registry.RegistryVersion);
        Assert.Contains(registry.GetAll(), function => function.Name == "min" && function.Version == 1);
        Assert.Contains(registry.GetAll(), function => function.Name == "max" && function.Version == 1);
    }

    [Fact]
    public void OperationApplicationDi_RegistersThePinnedFunctionRegistry()
    {
        var services = new ServiceCollection();
        services.AddOperationApplication();
        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<IExpressionFunctionRegistry>();

        Assert.Equal(1, registry.RegistryVersion);
        Assert.Contains(registry.GetAll(), function => function.Name == "min");
    }

    [Fact]
    public void OperationApplicationDi_AlwaysUsesCompositeOutboxRouter()
    {
        var services = new ServiceCollection();
        services.AddScoped<IOutboxDeliveryHandler, NoOpOutboxDeliveryHandler>();

        services.AddOperationApplication();

        using var provider = services.BuildServiceProvider();
        var handlers = provider.GetServices<IOutboxDeliveryHandler>().ToArray();

        Assert.IsType<CompositeOutboxDeliveryHandler>(Assert.Single(handlers));
    }

    [Fact]
    public void Load_RejectsMalformedJsonWithoutReturningParserDetails()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            JsonExpressionFunctionRegistryLoader.Load("{not-json"));

        Assert.Equal("Function registry artifact is invalid or unsupported.", exception.Message);
    }
}
