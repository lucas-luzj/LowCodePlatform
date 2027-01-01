using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Evaluation;
using LowCodePlatform.Expressions.Engine.Parsing;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Workflow.Contracts;

namespace LowCodePlatform.Workflow.Application.Services;

/// <summary>
/// Pure helpers for workflow input mappings and transition conditions. OperationV1 parsing and
/// evaluation are consumed from the shared Expressions Engine; this module only adapts trusted
/// workflow context/input JSON to the Engine contracts and maps diagnostics to Workflow errors.
/// </summary>
public static class WorkflowExpressionEvaluator
{
    private static readonly JsonElement EmptyObjectElement = CreateEmptyObject();
    private static readonly LegacyOperationV1ExpressionParser Parser = new();
    private static readonly LegacyOperationV1Evaluator Evaluator = new();
    private static readonly ExpressionEvaluationBudget EvaluationBudget = new(
        OperationContractConstants.MaxExpressionSteps,
        TimeSpan.FromMilliseconds(OperationContractConstants.DefaultExpressionTimeoutMilliseconds),
        OperationContractConstants.MaxExpressionDepth,
        OperationContractConstants.MaxExpressionNodes);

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

        var evaluationContext = CreateEvaluationContext(
            context,
            fallbackInput ?? context,
            BuildLegacyContext(context));
        var result = new JsonObject();
        foreach (var (key, expressionElement) in mapping.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var expression = ParseExpression(expressionElement);
            var value = EvaluateExpression(expression, evaluationContext);
            result[key] = ExpressionValueToNode(value);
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

        var evaluationContext = CreateEvaluationContext(context, result, BuildLegacyContext(context));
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

            var expression = ParseExpression(transition.When!.Value);
            if (EvaluateCondition(expression, evaluationContext))
            {
                return transition;
            }
        }

        return null;
    }

    private static ExpressionNode ParseExpression(JsonElement expression)
    {
        try
        {
            return Parser.Parse(expression, OperationContractConstants.MaxExpressionDepth);
        }
        catch (ExpressionParseException exception)
        {
            const string message = "Workflow expression is invalid.";
            var diagnostic = new WorkflowDiagnostic(
                WorkflowErrorCodes.ExpressionInvalid,
                WorkflowDiagnosticSeverity.Error,
                exception.Path,
                message);
            throw WorkflowException.WithDiagnostics(
                WorkflowErrorCodes.ExpressionInvalid,
                message,
                [diagnostic],
                422,
                exception);
        }
    }

    private static ExpressionValue EvaluateExpression(
        ExpressionNode expression,
        ExpressionEvaluationContext context)
    {
        try
        {
            return Evaluator.Evaluate(expression, context, EvaluationBudget);
        }
        catch (ExpressionEvaluationException exception)
        {
            throw MapEvaluationException(exception);
        }
    }

    private static bool EvaluateCondition(
        ExpressionNode expression,
        ExpressionEvaluationContext context)
    {
        try
        {
            return Evaluator.EvaluateCondition(expression, context, EvaluationBudget);
        }
        catch (ExpressionEvaluationException exception)
        {
            throw MapEvaluationException(exception);
        }
    }

    private static WorkflowException MapEvaluationException(ExpressionEvaluationException exception)
    {
        var invalid = string.Equals(
            exception.Code,
            ExpressionEvaluationErrorCodes.RuleInvalid,
            StringComparison.Ordinal);
        var code = invalid ? WorkflowErrorCodes.ExpressionInvalid : WorkflowErrorCodes.Failed;
        var statusCode = invalid ? 422 : 500;
        var message = invalid
            ? "Workflow expression is invalid."
            : "Workflow expression evaluation failed.";
        var diagnostic = new WorkflowDiagnostic(
            code,
            WorkflowDiagnosticSeverity.Error,
            "$",
            message);
        return WorkflowException.WithDiagnostics(
            code,
            message,
            [diagnostic],
            statusCode,
            exception);
    }

    private static ExpressionEvaluationContext CreateEvaluationContext(
        JsonElement fields,
        JsonElement? input,
        IReadOnlyDictionary<string, ExpressionValue> legacyContext)
    {
        var fieldValues = new Dictionary<string, ExpressionValue>(StringComparer.Ordinal);
        if (fields.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in fields.EnumerateObject())
            {
                fieldValues[property.Name] = ConvertJsonValue(property.Value);
            }
        }

        var inputValues = new Dictionary<string, ExpressionValue>(StringComparer.Ordinal);
        if (input is { ValueKind: JsonValueKind.Object } inputObject)
        {
            foreach (var property in inputObject.EnumerateObject())
            {
                FlattenInput(property.Value, property.Name, inputValues);
            }
        }

        return new ExpressionEvaluationContext(
            fieldValues,
            inputValues,
            LegacyContext: legacyContext);
    }

    private static void FlattenInput(
        JsonElement element,
        string path,
        IDictionary<string, ExpressionValue> values)
    {
        values[path] = ConvertJsonValue(element);
        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            var childPath = string.IsNullOrEmpty(path) ? property.Name : path + "." + property.Name;
            FlattenInput(property.Value, childPath, values);
        }
    }

    private static ExpressionValue ConvertJsonValue(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Undefined => new ExpressionValue.MissingValue(),
            JsonValueKind.Null => new ExpressionValue.NullValue(),
            JsonValueKind.True => new ExpressionValue.BooleanValue(true),
            JsonValueKind.False => new ExpressionValue.BooleanValue(false),
            JsonValueKind.Number when element.TryGetDecimal(out var number) => new ExpressionValue.DecimalValue(number),
            JsonValueKind.Number => new ExpressionValue.UnknownValue(),
            JsonValueKind.String => new ExpressionValue.StringValue(element.GetString() ?? string.Empty),
            JsonValueKind.Array => new ExpressionValue.ListValue(
                element.EnumerateArray().Select(ConvertJsonValue).ToArray()),
            JsonValueKind.Object => new ExpressionValue.UnknownValue(),
            _ => new ExpressionValue.UnknownValue()
        };

    private static IReadOnlyDictionary<string, ExpressionValue> BuildLegacyContext(JsonElement context)
    {
        var values = new Dictionary<string, ExpressionValue>(StringComparer.Ordinal);
        if (context.ValueKind == JsonValueKind.Object
            && context.TryGetProperty(WorkflowContext.MetadataKey, out var metadata)
            && metadata.ValueKind == JsonValueKind.Object)
        {
            values[LegacyOperationV1Catalog.PrincipalId] = ReadString(metadata, "principal_id");
            values[LegacyOperationV1Catalog.ActiveDepartmentId] = ReadString(metadata, "active_department_id");
            values[LegacyOperationV1Catalog.CorrelationId] = ReadString(metadata, "correlation_id");
            values[LegacyOperationV1Catalog.TargetEntityId] = ReadString(metadata, "target_entity_id");
            values[LegacyOperationV1Catalog.TargetRecordId] = ReadString(metadata, "target_record_id");
        }

        values[LegacyOperationV1Catalog.Source] = new ExpressionValue.StringValue("workflow");
        return values;
    }

    private static ExpressionValue ReadString(JsonElement metadata, string name)
    {
        if (metadata.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();
            if (!string.IsNullOrEmpty(text))
            {
                return new ExpressionValue.StringValue(text);
            }
        }

        return new ExpressionValue.NullValue();
    }

    private static JsonNode? ExpressionValueToNode(ExpressionValue value) => value switch
    {
        ExpressionValue.NullValue or ExpressionValue.MissingValue or ExpressionValue.UnknownValue => null,
        ExpressionValue.BooleanValue boolean => JsonValue.Create(boolean.Value),
        ExpressionValue.IntegerValue integer => JsonValue.Create(integer.Value),
        ExpressionValue.DecimalValue number => JsonValue.Create(number.Value),
        ExpressionValue.StringValue text => JsonValue.Create(text.Value),
        ExpressionValue.ListValue list => new JsonArray(list.Items.Select(ExpressionValueToNode).ToArray()),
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
