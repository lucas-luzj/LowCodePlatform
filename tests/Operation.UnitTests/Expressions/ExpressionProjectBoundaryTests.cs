using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Expressions;

public sealed class ExpressionProjectBoundaryTests
{
    [Fact]
    public void ContractsAssembly_DoesNotReferenceBusinessModules()
    {
        var references = typeof(ExpressionNode).Assembly
            .GetReferencedAssemblies()
            .Select(static assembly => assembly.Name)
            .Where(static name => name is not null)
            .ToArray();

        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Operation", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Workflow", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Definition", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Query", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Authorization", StringComparison.Ordinal));
    }

    [Fact]
    public void EngineAssembly_ReferencesContractsButNoBusinessModules()
    {
        var references = typeof(ExpressionEngineAssemblyMarker).Assembly
            .GetReferencedAssemblies()
            .Select(static assembly => assembly.Name)
            .Where(static name => name is not null)
            .ToArray();

        Assert.Contains(references, static name => name == "Platform.Expressions.Contracts");
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Operation", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Workflow", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Definition", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Query", StringComparison.Ordinal));
        Assert.DoesNotContain(references, static name => name!.StartsWith("LowCodePlatform.Authorization", StringComparison.Ordinal));
    }

    [Fact]
    public void ComputedFieldParseOptions_UseFrozenR1ExpressionBudgets()
    {
        var options = ExpressionParseOptions.ForComputedField(ComputedFieldMode.Display);
        Assert.Equal(ExpressionDialect.ComputedFieldV2, options.Dialect);
        Assert.Equal(16, options.MaxDepth);
        Assert.Equal(128, options.MaxNodes);
        Assert.Equal(8, options.MaxRelationshipPathLength);
        Assert.Equal(256, options.MaxLiteralListItems);

        var budget = ExpressionDependencyBudget.ComputedFieldV1;
        Assert.Equal(8, budget.MaxDependencyDepth);
        Assert.Equal(64, budget.MaxDependencyNodes);
        Assert.Equal(32, budget.MaxFanout);
        Assert.Equal(16, budget.MaxExpressionDepth);
        Assert.Equal(128, budget.MaxExpressionNodes);
    }

    [Fact]
    public void ComputedFieldModes_AreExplicitAndQueryStoredAreNotLost()
    {
        Assert.Equal(
            new[] { ComputedFieldMode.Display, ComputedFieldMode.Query, ComputedFieldMode.Business, ComputedFieldMode.Stored },
            Enum.GetValues<ComputedFieldMode>());
    }
}
