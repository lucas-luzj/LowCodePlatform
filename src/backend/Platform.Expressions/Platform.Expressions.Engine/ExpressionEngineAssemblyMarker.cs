using LowCodePlatform.Expressions.Contracts;

namespace LowCodePlatform.Expressions.Engine;

/// <summary>
/// Assembly boundary marker. The Engine depends only on Platform.Expressions.Contracts;
/// it deliberately has no dependency on Operation, Workflow, Definition, BQM or A3.
/// </summary>
public static class ExpressionEngineAssemblyMarker
{
    public static Type ContractsRootType => typeof(ExpressionNode);
}
