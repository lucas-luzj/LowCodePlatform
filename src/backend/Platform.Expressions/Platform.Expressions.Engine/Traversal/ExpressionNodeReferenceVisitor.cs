using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;

namespace LowCodePlatform.Expressions.Engine.Traversal;

/// <summary>
/// Resource limits for AST reference traversal. V1 and V2 deliberately use separate frozen
/// budgets so adding ComputedField support cannot silently tighten legacy Operation behavior.
/// </summary>
public sealed record ExpressionNodeTraversalBudget(int MaxDepth, int MaxNodes)
{
    public static ExpressionNodeTraversalBudget OperationV1 { get; } = new(32, 500);

    public static ExpressionNodeTraversalBudget ComputedFieldV2 { get; } = new(16, 128);
}

/// <summary>
/// The single iterative visitor for expression references. It never resolves references or
/// reads data; callers receive AST nodes and remain responsible for authorization and lookup.
/// Traversal order matches the legacy Operation visitor for V1 nodes.
/// </summary>
public static class ExpressionNodeReferenceVisitor
{
    public static void Visit(
        ExpressionNode expression,
        ExpressionNodeTraversalBudget budget,
        Action<FieldReferenceExpressionNode>? onField = null,
        Action<InputReferenceExpressionNode>? onInput = null,
        Action<FieldPathReferenceExpressionNode>? onFieldPath = null,
        Action<AggregateReferenceExpressionNode>? onAggregate = null)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(budget);
        if (budget.MaxDepth < 1 || budget.MaxNodes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(budget), "Expression traversal budgets must be positive.");
        }

        var stack = new Stack<(ExpressionNode Node, int Depth)>();
        stack.Push((expression, 1));
        var visited = 0;

        while (stack.Count > 0)
        {
            var (node, depth) = stack.Pop();
            visited++;
            if (depth > budget.MaxDepth || visited > budget.MaxNodes)
            {
                throw new ExpressionParseException(
                    ExpressionParseDiagnosticCodes.BudgetExceeded,
                    "Expression reference traversal exceeded its resource budget.",
                    "$");
            }

            switch (node)
            {
                case LiteralExpressionNode:
                    break;

                case FieldReferenceExpressionNode field:
                    onField?.Invoke(field);
                    break;

                case InputReferenceExpressionNode input:
                    onInput?.Invoke(input);
                    break;

                case FieldPathReferenceExpressionNode fieldPath:
                    onFieldPath?.Invoke(fieldPath);
                    break;

                case AggregateReferenceExpressionNode aggregate:
                    onAggregate?.Invoke(aggregate);
                    if (aggregate.Filter is not null)
                    {
                        stack.Push((aggregate.Filter, depth + 1));
                    }

                    break;

                case LegacyContextReferenceExpressionNode:
                    // Context references are not field dependencies. V2 parser rejects them.
                    break;

                case UnaryExpressionNode unary:
                    stack.Push((unary.Operand, depth + 1));
                    break;

                case BinaryExpressionNode binary:
                    // Keep the legacy visitor's deterministic right-before-left visit order.
                    stack.Push((binary.Left, depth + 1));
                    stack.Push((binary.Right, depth + 1));
                    break;

                case ConditionalExpressionNode conditional:
                    stack.Push((conditional.Condition, depth + 1));
                    stack.Push((conditional.Then, depth + 1));
                    stack.Push((conditional.Else, depth + 1));
                    break;

                case FunctionCallExpressionNode call:
                    // Push in declaration order; the stack visits arguments in reverse order,
                    // matching Operation 1.0.0 field/input collection behavior.
                    foreach (var argument in call.Arguments)
                    {
                        stack.Push((argument, depth + 1));
                    }

                    break;

                default:
                    throw new ExpressionParseException(
                        ExpressionParseDiagnosticCodes.InvalidExpression,
                        "Expression contains an unsupported AST node.",
                        "$");
            }
        }
    }
}
