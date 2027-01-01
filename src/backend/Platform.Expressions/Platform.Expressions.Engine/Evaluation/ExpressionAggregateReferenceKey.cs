using System.Security.Cryptography;
using System.Text;
using LowCodePlatform.Expressions.Contracts;

namespace LowCodePlatform.Expressions.Engine.Evaluation;

/// <summary>
/// Stable identity for a pre-authorized aggregate result. The key includes the aggregate filter
/// AST so a caller cannot accidentally reuse an unfiltered result for a filtered aggregate.
/// It is an identity only; it does not authorize or fetch the referenced data.
/// </summary>
public static class ExpressionAggregateReferenceKey
{
    public static string Create(AggregateReferenceExpressionNode aggregate)
    {
        ArgumentNullException.ThrowIfNull(aggregate);
        var builder = new StringBuilder();
        AppendPart(builder, "aggregate-v1");
        AppendPart(builder, aggregate.Function.ToString());
        AppendPart(builder, aggregate.RelationshipId);
        AppendPart(builder, aggregate.FieldId);
        if (aggregate.Filter is null)
        {
            AppendPart(builder, "no-filter");
        }
        else
        {
            AppendPart(builder, "filter");
            AppendNode(builder, aggregate.Filter, depth: 1, ref UnsafeCounter.Zero);
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return "agg:v1:" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void AppendNode(StringBuilder builder, ExpressionNode node, int depth, ref int count)
    {
        count++;
        if (depth > 16 || count > 128)
        {
            throw new ArgumentException("Aggregate filter exceeds the frozen expression identity budget.", nameof(node));
        }

        switch (node)
        {
            case LiteralExpressionNode literal:
                AppendPart(builder, "literal");
                AppendPart(builder, literal.Value.GetRawText());
                break;
            case FieldReferenceExpressionNode field:
                AppendPart(builder, "field");
                AppendPart(builder, field.FieldId);
                break;
            case FieldPathReferenceExpressionNode fieldPath:
                AppendPart(builder, "field-path");
                AppendPart(builder, fieldPath.FieldId);
                AppendPart(builder, fieldPath.RelationshipPath.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                foreach (var part in fieldPath.RelationshipPath)
                    AppendPart(builder, part);
                break;
            case AggregateReferenceExpressionNode nested:
                AppendPart(builder, "nested-aggregate");
                AppendPart(builder, nested.Function.ToString());
                AppendPart(builder, nested.RelationshipId);
                AppendPart(builder, nested.FieldId);
                if (nested.Filter is null)
                {
                    AppendPart(builder, "no-filter");
                }
                else
                {
                    AppendPart(builder, "filter");
                    AppendNode(builder, nested.Filter, depth + 1, ref count);
                }
                break;
            case InputReferenceExpressionNode input:
                AppendPart(builder, "input");
                AppendPart(builder, input.Path);
                break;
            case LegacyContextReferenceExpressionNode context:
                AppendPart(builder, "legacy-context");
                AppendPart(builder, context.Name);
                break;
            case UnaryExpressionNode unary:
                AppendPart(builder, "unary");
                AppendPart(builder, unary.Operator);
                AppendNode(builder, unary.Operand, depth + 1, ref count);
                break;
            case BinaryExpressionNode binary:
                AppendPart(builder, "binary");
                AppendPart(builder, binary.Operator);
                AppendNode(builder, binary.Left, depth + 1, ref count);
                AppendNode(builder, binary.Right, depth + 1, ref count);
                break;
            case ConditionalExpressionNode conditional:
                AppendPart(builder, "conditional");
                AppendNode(builder, conditional.Condition, depth + 1, ref count);
                AppendNode(builder, conditional.Then, depth + 1, ref count);
                AppendNode(builder, conditional.Else, depth + 1, ref count);
                break;
            case FunctionCallExpressionNode call:
                AppendPart(builder, "call");
                AppendPart(builder, call.Function);
                AppendPart(builder, call.Arguments.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                foreach (var argument in call.Arguments)
                    AppendNode(builder, argument, depth + 1, ref count);
                break;
            default:
                throw new ArgumentException("Aggregate filter contains an unsupported AST node.", nameof(node));
        }
    }

    private static void AppendPart(StringBuilder builder, string? value)
    {
        if (value is null)
        {
            builder.Append("-1:");
            return;
        }

        builder.Append(value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.Append(':');
        builder.Append(value);
    }

    private static class UnsafeCounter
    {
        // Used only to ensure a fresh counter for the top-level filter traversal.
        public static int Zero => 0;
    }
}
