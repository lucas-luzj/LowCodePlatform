namespace LowCodePlatform.Operation.Domain.Rules;

/// <summary>
/// Static AST traversal helpers that collect field and input references from a parsed
/// <see cref="RuleExpression"/> without evaluating it.
/// </summary>
public static class RuleExpressionFields
{
    public static IReadOnlyList<string> CollectFieldReferences(RuleExpression expression)
    {
        var fields = new List<string>();
        Visit(
            expression,
            fieldRef =>
            {
                if (!fields.Contains(fieldRef.FieldId, StringComparer.Ordinal))
                {
                    fields.Add(fieldRef.FieldId);
                }
            },
            onInput: null);
        return fields;
    }

    public static IReadOnlyList<string> CollectInputPaths(RuleExpression expression)
    {
        var paths = new List<string>();
        Visit(
            expression,
            onField: null,
            inputRef =>
            {
                if (!paths.Contains(inputRef.Path, StringComparer.Ordinal))
                {
                    paths.Add(inputRef.Path);
                }
            });
        return paths;
    }

    public static void Visit(
        RuleExpression expression,
        Action<FieldRefExpression>? onField,
        Action<InputRefExpression>? onInput)
    {
        if (expression is null)
        {
            return;
        }

        var stack = new Stack<RuleExpression>();
        stack.Push(expression);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            switch (current)
            {
                case FieldRefExpression fieldRef:
                    onField?.Invoke(fieldRef);
                    break;
                case InputRefExpression inputRef:
                    onInput?.Invoke(inputRef);
                    break;
                case UnaryExpression unary:
                    stack.Push(unary.Operand);
                    break;
                case BinaryExpression binary:
                    stack.Push(binary.Left);
                    stack.Push(binary.Right);
                    break;
                case ConditionalExpression conditional:
                    stack.Push(conditional.Condition);
                    stack.Push(conditional.Then);
                    stack.Push(conditional.Else);
                    break;
                case FunctionCallExpression call:
                    foreach (var argument in call.Arguments)
                    {
                        stack.Push(argument);
                    }

                    break;
            }
        }
    }
}
