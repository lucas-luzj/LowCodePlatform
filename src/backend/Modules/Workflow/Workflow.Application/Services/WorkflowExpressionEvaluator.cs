using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Rules;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Workflow.Application.Services;

/// <summary>
/// Pure helpers for evaluating workflow input mappings and transition conditions using the
/// restricted Operation rule expression AST. No IO, reflection or dynamic code is involved.
/// </summary>
public static class WorkflowExpressionEvaluator
{
    private static readonly JsonElement EmptyObjectElement = CreateEmptyObject();

    /// <summary>
    /// Builds operation input from <c>input_mapping</c>. Without a mapping the fallback input
    /// (the workflow start input) is forwarded unchanged.
    /// </summary>
    public static JsonElement BuildOperationInput(
        WorkflowStep step,
        JsonElement context,
        JsonElement? fallbackInput)
    {
        ArgumentNullException.ThrowIfNull(step);

        if (step.InputMapping is not { Count: > 0 } mapping)
        {
            return fallbackInput is { } fallback && fallback.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
                ? fallback.Clone()
                : EmptyObjectElement.Clone();
        }

        var ruleContext = BuildRuleContext(context);
        var result = new JsonObject();
        foreach (var (key, expressionElement) in mapping.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var expression = RuleExpressionParser.Parse(expressionElement);
            var evaluation = new RuleEvaluationContext(
                fields: context,
                input: fallbackInput ?? context,
                context: ruleContext);
            var value = RuleEvaluator.Evaluate(expression, evaluation);
            result[key] = RuleValueToNode(value);
        }

        return ToElement(result);
    }

    /// <summary>
    /// Selects the first matching transition. When <paramref name="conditionalOnly"/> is true,
    /// unconditional transitions are ignored (used for rejection/timeout branches).
    /// </summary>
    public static WorkflowTransition? SelectTransition(
        WorkflowStep step,
        JsonElement context,
        JsonElement? result,
        bool conditionalOnly)
    {
        ArgumentNullException.ThrowIfNull(step);

        var ruleContext = BuildRuleContext(context);
        foreach (var transition in step.Transitions ?? [])
        {
            var hasCondition = transition.When is { } when
                && when.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
            if (!hasCondition)
            {
                if (!conditionalOnly)
                {
                    return transition;
                }

                continue;
            }

            var expression = RuleExpressionParser.Parse(transition.When!.Value);
            var evaluation = new RuleEvaluationContext(
                fields: context,
                input: result,
                context: ruleContext);
            if (RuleEvaluator.EvaluateCondition(expression, evaluation))
            {
                return transition;
            }
        }

        return null;
    }

    public static IReadOnlyDictionary<string, RuleValue> BuildRuleContext(JsonElement context)
    {
        var values = new Dictionary<string, RuleValue>(StringComparer.Ordinal);
        if (context.ValueKind == JsonValueKind.Object
            && context.TryGetProperty(WorkflowContext.MetadataKey, out var metadata)
            && metadata.ValueKind == JsonValueKind.Object)
        {
            values[RuleContextFields.PrincipalId] = ReadString(metadata, "principal_id");
            values[RuleContextFields.ActiveDepartmentId] = ReadString(metadata, "active_department_id");
            values[RuleContextFields.CorrelationId] = ReadString(metadata, "correlation_id");
            values[RuleContextFields.TargetEntityId] = ReadString(metadata, "target_entity_id");
            values[RuleContextFields.TargetRecordId] = ReadString(metadata, "target_record_id");
        }

        values[RuleContextFields.Source] = RuleValue.FromString("workflow");
        return values;
    }

    private static RuleValue ReadString(JsonElement metadata, string name)
    {
        if (metadata.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();
            if (!string.IsNullOrEmpty(text))
            {
                return RuleValue.FromString(text);
            }
        }

        return RuleValue.Null;
    }

    private static JsonNode? RuleValueToNode(RuleValue value) => value.Kind switch
    {
        RuleValueKind.Null or RuleValueKind.Missing or RuleValueKind.Unknown => null,
        RuleValueKind.Bool => JsonValue.Create(value.BoolValue),
        RuleValueKind.Number => JsonValue.Create(value.NumberValue),
        RuleValueKind.String => JsonValue.Create(value.StringValue ?? string.Empty),
        RuleValueKind.List => new JsonArray(value.ListValue.Select(RuleValueToNode).ToArray()),
        _ => null
    };

    private static JsonElement ToElement(JsonNode node)
    {
        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }

    private static JsonElement CreateEmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}

/// <summary>Validates HumanTask completion input against its declared JSON Schema.</summary>
public static class WorkflowTaskInputValidator
{
    private static readonly JsonElement EmptyObjectElement = CreateEmptyObject();

    public static void Validate(JsonElement? schema, JsonElement? input)
    {
        if (schema is null || schema.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return;
        }

        if (schema.Value.ValueKind != JsonValueKind.Object)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.TaskInputInvalid,
                "HumanTask input_schema must be a JSON Schema object.",
                422);
        }

        JsonSchema compiled;
        try
        {
            compiled = JsonSchema.FromText(schema.Value.GetRawText());
        }
        catch (Exception exception)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.TaskInputInvalid,
                $"HumanTask input_schema could not be compiled: {exception.Message}",
                422,
                innerException: exception);
        }

        var instance = input is { } value && value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
            ? value
            : EmptyObjectElement;
        EvaluationResults results;
        try
        {
            results = compiled.Evaluate(instance, new EvaluationOptions
            {
                OutputFormat = OutputFormat.List,
                RequireFormatValidation = false,
                ValidateAgainstMetaSchema = false
            });
        }
        catch (Exception exception)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.TaskInputInvalid,
                $"HumanTask input schema evaluation failed: {exception.Message}",
                422,
                innerException: exception);
        }

        if (!results.IsValid)
        {
            var message = ExtractFirstError(results) ?? "HumanTask input does not match input_schema.";
            throw WorkflowException.WithDiagnostics(
                WorkflowErrorCodes.TaskInputInvalid,
                $"HumanTask input is invalid: {message}",
                [new WorkflowDiagnostic(WorkflowErrorCodes.TaskInputInvalid, WorkflowDiagnosticSeverity.Error, "$", message)],
                422);
        }
    }

    private static string? ExtractFirstError(EvaluationResults results)
    {
        if (results.Errors is { Count: > 0 })
        {
            foreach (var error in results.Errors)
            {
                if (!string.IsNullOrWhiteSpace(error.Value))
                {
                    return error.Value;
                }
            }
        }

        if (results.Details is { Count: > 0 })
        {
            foreach (var detail in results.Details)
            {
                if (detail is null || detail.IsValid)
                {
                    continue;
                }

                var nested = ExtractFirstError(detail);
                if (!string.IsNullOrWhiteSpace(nested))
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private static JsonElement CreateEmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}
