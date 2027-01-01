using LowCodePlatform.Expressions.Engine.Parsing;
using LowCodePlatform.Expressions.Engine.Traversal;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Domain.Rules;

/// <summary>
/// Operation 1.0.0 compatibility facade for shared Engine AST reference traversal.
/// The Engine owns traversal; this type only maps the public legacy AST and preserves
/// the original field/input callback API and deterministic de-duplication order.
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

        try
        {
            ExpressionNodeReferenceVisitor.Visit(
                RuleExpressionParser.ToExpressionNode(expression),
                ExpressionNodeTraversalBudget.OperationV1,
                onField: field => onField?.Invoke(new FieldRefExpression(field.FieldId)),
                onInput: input => onInput?.Invoke(new InputRefExpression(input.Path)));
        }
        catch (ExpressionParseException exception)
            when (exception.Code == ExpressionParseDiagnosticCodes.BudgetExceeded)
        {
            throw OperationException.RuleBudgetExceeded(exception.Message);
        }
        catch (ExpressionParseException exception)
        {
            throw OperationException.RuleInvalid(exception.Message, exception.Path);
        }
    }
}
