using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Functions;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Expressions;

public sealed class ExpressionFunctionRegistryTests
{
    [Fact]
    public void Constructor_RejectsDuplicateNamesUsingOrdinalIdentity()
    {
        var functions = new[]
        {
            Function("round"),
            Function("round")
        };

        var exception = Assert.Throws<ArgumentException>(() =>
            new InMemoryExpressionFunctionRegistry(1, functions));

        Assert.Contains("duplicate", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Constructor_RejectsNonDeterministicFunctions()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            new InMemoryExpressionFunctionRegistry(1, [Function("now", deterministic: false)]));

        Assert.Contains("deterministic", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Constructor_RejectsInvalidSemanticVersionAndUnknownModes()
    {
        Assert.Throws<ArgumentException>(() =>
            new InMemoryExpressionFunctionRegistry(1, [Function("round", introducedIn: "latest")]));

        Assert.Throws<ArgumentException>(() =>
            new InMemoryExpressionFunctionRegistry(1, [Function(
                "round",
                modes: new HashSet<ComputedFieldMode> { (ComputedFieldMode)999 })]));
    }

    [Fact]
    public void Constructor_RejectsRequiredParameterAfterOptionalParameter()
    {
        var definition = Function("sample") with
        {
            Parameters =
            [
                new ExpressionFunctionParameter("optional_value", ExpressionTypeDescriptor.Any, Optional: true),
                new ExpressionFunctionParameter("required_value", ExpressionTypeDescriptor.Any)
            ]
        };

        Assert.Throws<ArgumentException>(() =>
            new InMemoryExpressionFunctionRegistry(1, [definition]));
    }

    [Fact]
    public void Registry_SnapshotsInputsAndReturnsStableOrdinalOrder()
    {
        var parameters = new List<ExpressionFunctionParameter>
        {
            new("value", ExpressionTypeDescriptor.Decimal)
        };
        var modes = new HashSet<ComputedFieldMode> { ComputedFieldMode.Display };
        var first = Function("zeta") with { Parameters = parameters, ModeAllowlist = modes };
        var second = Function("alpha");
        var definitions = new List<ExpressionFunctionDefinition> { first, second };

        var registry = new InMemoryExpressionFunctionRegistry(1, definitions);
        parameters.Clear();
        modes.Clear();
        definitions.Clear();

        Assert.Equal(new[] { "alpha", "zeta" }, registry.GetAll().Select(item => item.Name));
        Assert.True(registry.TryGet("zeta", out var stored));
        Assert.NotNull(stored);
        Assert.Single(stored.Parameters);
        Assert.Contains(ComputedFieldMode.Display, stored.ModeAllowlist);
        Assert.False(registry.TryGet("ZETA", out _));
    }

    private static ExpressionFunctionDefinition Function(
        string name,
        bool deterministic = true,
        string introducedIn = "2.0.0",
        IReadOnlySet<ComputedFieldMode>? modes = null) =>
        new(
            Name: name,
            Version: 1,
            Parameters: [new ExpressionFunctionParameter("value", ExpressionTypeDescriptor.Any)],
            ReturnType: ExpressionTypeDescriptor.Any,
            Deterministic: deterministic,
            NullSemantics: ExpressionNullSemantics.Propagate,
            ModeAllowlist: modes ?? new HashSet<ComputedFieldMode> { ComputedFieldMode.Display },
            IntroducedIn: introducedIn);
}
