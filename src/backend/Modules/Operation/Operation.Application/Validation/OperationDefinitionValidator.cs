using System.Text.Json;
using Json.Schema;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;
using LowCodePlatform.Operation.Domain.Rules;

namespace LowCodePlatform.Operation.Application.Validation;

/// <summary>Validated operation definition document paired with its parsed domain model.</summary>
public sealed record ValidatedOperationDefinition(
    OperationDefinitionDocument Document,
    OperationDefinition Definition);

/// <summary>
/// Offline JSON Schema (Draft 2020-12) and domain validator for operation definitions, inputs
/// and outputs. Operation definition documents are validated against the frozen schema in
/// <c>definitions/schemas/operation/</c>; input/output schema failures map to
/// <see cref="OperationErrorCodes.InputInvalid"/> / <see cref="OperationErrorCodes.OutputInvalid"/>
/// with HTTP 422.
/// </summary>
public sealed class OperationDefinitionValidator
{
    private const string RootPath = "$";

    private static readonly JsonSerializerOptions DocumentJsonOptions = new()
    {
        PropertyNameCaseInsensitive = false
    };

    private readonly IReadOnlyList<(Uri SchemaUri, JsonSchema Schema)> _registeredSchemas;
    private readonly JsonSchema _operationSchema;

    private OperationDefinitionValidator(
        IReadOnlyList<(Uri SchemaUri, JsonSchema Schema)> registeredSchemas,
        JsonSchema operationSchema)
    {
        _registeredSchemas = registeredSchemas;
        _operationSchema = operationSchema;
    }

    public static OperationDefinitionValidator CreateDefault()
    {
        var directory = FindOperationSchemaDirectory();
        var operationSchemaPath = Path.Combine(directory, "operation-definition.schema.json");
        var expressionSchemaPath = Path.Combine(directory, "expression.schema.json");
        return CreateFromFiles(operationSchemaPath, expressionSchemaPath);
    }

    public static OperationDefinitionValidator CreateFromFiles(string operationSchemaPath, string expressionSchemaPath)
    {
        if (!File.Exists(operationSchemaPath))
        {
            throw new FileNotFoundException("Operation definition schema was not found.", operationSchemaPath);
        }

        if (!File.Exists(expressionSchemaPath))
        {
            throw new FileNotFoundException("Rule expression schema was not found.", expressionSchemaPath);
        }

        var operationText = File.ReadAllText(operationSchemaPath);
        var expressionText = File.ReadAllText(expressionSchemaPath);
        var operationSchema = JsonSchema.FromText(operationText);
        var expressionSchema = JsonSchema.FromText(expressionText);

        var registered = new List<(Uri SchemaUri, JsonSchema Schema)>
        {
            (ReadSchemaUri(operationText), operationSchema),
            (ReadSchemaUri(expressionText), expressionSchema)
        };

        return new OperationDefinitionValidator(registered, operationSchema);
    }

    /// <summary>
    /// Validates an operation definition document (JSON Schema + domain parser + expression type
    /// checking + input/output schema syntax). Throws <see cref="OperationException"/> with HTTP 422
    /// on any violation.
    /// </summary>
    public ValidatedOperationDefinition ValidateDocument(JsonElement document)
    {
        if (document.ValueKind != JsonValueKind.Object)
        {
            throw InvalidDefinition("Operation definition must be a JSON object.", RootPath);
        }

        var results = _operationSchema.Evaluate(document, CreateOperationOptions());
        if (!results.IsValid)
        {
            var diagnostics = new List<OperationDiagnostic>();
            CollectErrors(results, diagnostics, OperationErrorCodes.DefinitionInvalid, new HashSet<string>(StringComparer.Ordinal));
            if (diagnostics.Count == 0)
            {
                diagnostics.Add(new OperationDiagnostic(
                    OperationErrorCodes.DefinitionInvalid,
                    OperationDiagnosticSeverity.Error,
                    RootPath,
                    "Operation definition failed schema validation."));
            }

            throw OperationException.WithDiagnostics(
                OperationErrorCodes.DefinitionInvalid,
                $"Operation definition is invalid: {diagnostics[0].Message}",
                diagnostics,
                httpStatusCode: 422);
        }

        OperationDefinitionDocument? parsedDocument;
        try
        {
            parsedDocument = document.Deserialize<OperationDefinitionDocument>(DocumentJsonOptions);
        }
        catch (JsonException exception)
        {
            throw new OperationException(
                OperationErrorCodes.DefinitionInvalid,
                $"Operation definition does not match the contract: {exception.Message}",
                422,
                innerException: exception);
        }

        if (parsedDocument is null)
        {
            throw InvalidDefinition("Operation definition must not be null.", RootPath);
        }

        // Throws DefinitionInvalid / RuleInvalid (HTTP 422) on semantic or expression issues.
        var definition = OperationDefinitionParser.Parse(parsedDocument);

        EnsureSchemaObject(definition.InputSchema, "$.input_schema");
        EnsureSchemaObject(definition.OutputSchema, "$.output_schema");
        TypeCheckExpressions(definition);

        return new ValidatedOperationDefinition(parsedDocument, definition);
    }

    /// <summary>Validates operation input against the definition input schema.</summary>
    public void ValidateInput(JsonElement schema, JsonElement input)
    {
        var diagnostics = EvaluateInstance(schema, input, OperationErrorCodes.InputInvalid);
        if (diagnostics.Count > 0)
        {
            throw OperationException.WithDiagnostics(
                OperationErrorCodes.InputInvalid,
                $"Operation input is invalid: {diagnostics[0].Message}",
                diagnostics,
                httpStatusCode: 422);
        }
    }

    /// <summary>Validates operation output against the definition output schema.</summary>
    public void ValidateOutput(JsonElement schema, JsonElement output)
    {
        var diagnostics = EvaluateInstance(schema, output, OperationErrorCodes.OutputInvalid);
        if (diagnostics.Count > 0)
        {
            throw OperationException.WithDiagnostics(
                OperationErrorCodes.OutputInvalid,
                $"Operation output is invalid: {diagnostics[0].Message}",
                diagnostics,
                httpStatusCode: 422);
        }
    }

    private List<OperationDiagnostic> EvaluateInstance(JsonElement schema, JsonElement instance, string code)
    {
        JsonSchema compiled;
        try
        {
            compiled = JsonSchema.FromText(schema.GetRawText());
        }
        catch (Exception exception)
        {
            throw new OperationException(
                code,
                $"Schema could not be compiled: {exception.Message}",
                422,
                innerException: exception);
        }

        EvaluationResults results;
        try
        {
            results = compiled.Evaluate(instance, CreateInstanceOptions());
        }
        catch (Exception exception)
        {
            throw new OperationException(
                code,
                $"Schema evaluation failed: {exception.Message}",
                422,
                innerException: exception);
        }

        if (results.IsValid)
        {
            return [];
        }

        var diagnostics = new List<OperationDiagnostic>();
        CollectErrors(results, diagnostics, code, new HashSet<string>(StringComparer.Ordinal));
        if (diagnostics.Count == 0)
        {
            diagnostics.Add(new OperationDiagnostic(code, OperationDiagnosticSeverity.Error, RootPath, "Value failed schema validation."));
        }

        return diagnostics;
    }

    private static void EnsureSchemaObject(JsonElement schema, string path)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            throw InvalidDefinition("Schema must be a JSON object.", path);
        }

        try
        {
            JsonSchema.FromText(schema.GetRawText());
        }
        catch (Exception exception)
        {
            throw OperationException.WithDiagnostics(
                OperationErrorCodes.DefinitionInvalid,
                $"Schema at {path} is not a valid JSON Schema: {exception.Message}",
                [new OperationDiagnostic(OperationErrorCodes.DefinitionInvalid, OperationDiagnosticSeverity.Error, path, exception.Message)],
                httpStatusCode: 422,
                innerException: exception);
        }
    }

    private static void TypeCheckExpressions(OperationDefinition definition)
    {
        var environment = BuildTypeEnvironment(definition.InputSchema);
        foreach (var precondition in definition.Preconditions)
        {
            RuleTypeChecker.CheckBooleanOrThrow(precondition.Expression, environment);
        }

        foreach (var invariant in definition.Invariants)
        {
            RuleTypeChecker.CheckBooleanOrThrow(invariant.Expression, environment);
        }

        foreach (var rule in definition.Rules)
        {
            RuleTypeChecker.CheckBooleanOrThrow(rule.Expression, environment);
        }

        foreach (var effect in definition.Effects)
        {
            RuleTypeChecker.CheckOrThrow(effect.Value, environment);
        }
    }

    /// <summary>
    /// Derives static types for operation inputs from the definition's <c>input_schema</c> so
    /// type mismatches on input references are diagnosed at publish/compile time instead of being
    /// silently coerced at runtime. Aggregate field types are not part of the definition document
    /// and therefore remain Unknown (checked at runtime by the evaluator).
    /// </summary>
    private static RuleTypeEnvironment BuildTypeEnvironment(JsonElement inputSchema)
    {
        var inputs = new Dictionary<string, RuleValueType>(StringComparer.Ordinal);
        if (inputSchema.ValueKind == JsonValueKind.Object
            && inputSchema.TryGetProperty("properties", out var properties)
            && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject())
            {
                var type = ResolveSchemaType(property.Value);
                if (type is { } resolved)
                {
                    inputs[property.Name] = resolved;
                }
            }
        }

        return new RuleTypeEnvironment(inputs: inputs);
    }

    private static RuleValueType? ResolveSchemaType(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object
            || !schema.TryGetProperty("type", out var typeElement))
        {
            return null;
        }

        if (typeElement.ValueKind == JsonValueKind.String)
        {
            return typeElement.GetString() switch
            {
                "boolean" => RuleValueType.Bool,
                "number" or "integer" => RuleValueType.Number,
                "string" => RuleValueType.String,
                "array" => RuleValueType.List,
                "null" => RuleValueType.Null,
                _ => null
            };
        }

        if (typeElement.ValueKind == JsonValueKind.Array)
        {
            RuleValueType? merged = null;
            foreach (var item in typeElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                RuleValueType? itemType = item.GetString() switch
                {
                    "boolean" => RuleValueType.Bool,
                    "number" or "integer" => RuleValueType.Number,
                    "string" => RuleValueType.String,
                    "array" => RuleValueType.List,
                    "null" => RuleValueType.Null,
                    _ => null
                };
                if (itemType is null)
                {
                    return null;
                }

                if (merged is null || merged == RuleValueType.Null)
                {
                    merged = itemType;
                }
                else if (itemType != RuleValueType.Null && itemType != merged)
                {
                    return null;
                }
            }

            return merged;
        }

        return null;
    }

    private EvaluationOptions CreateOperationOptions()
    {
        var options = new EvaluationOptions
        {
            OutputFormat = OutputFormat.Hierarchical,
            RequireFormatValidation = false,
            ValidateAgainstMetaSchema = false
        };
        options.SchemaRegistry.Fetch = static uri => throw new InvalidOperationException(
            $"Offline schema resolution failed: no schema is registered for '{uri}'.");
        foreach (var (schemaUri, schema) in _registeredSchemas)
        {
            options.SchemaRegistry.Register(schemaUri, schema);
        }

        return options;
    }

    private static EvaluationOptions CreateInstanceOptions() => new()
    {
        OutputFormat = OutputFormat.Hierarchical,
        RequireFormatValidation = false,
        ValidateAgainstMetaSchema = false
    };

    private static void CollectErrors(
        EvaluationResults result,
        List<OperationDiagnostic> diagnostics,
        string code,
        HashSet<string> seen)
    {
        if (result.IsValid)
        {
            return;
        }

        if (result.Errors is { Count: > 0 })
        {
            var rawPath = result.InstanceLocation?.ToString() ?? string.Empty;
            var path = string.IsNullOrEmpty(rawPath) ? RootPath : rawPath;
            foreach (var error in result.Errors)
            {
                var message = string.IsNullOrWhiteSpace(error.Value)
                    ? $"Schema keyword '{error.Key}' failed."
                    : error.Value;
                var dedupeKey = string.Concat(path, "\u001f", error.Key, "\u001f", message);
                if (seen.Add(dedupeKey))
                {
                    diagnostics.Add(new OperationDiagnostic(code, OperationDiagnosticSeverity.Error, path, message));
                }
            }
        }

        if (result.Details is { Count: > 0 })
        {
            foreach (var detail in result.Details)
            {
                if (detail is null || detail.IsValid)
                {
                    continue;
                }

                CollectErrors(detail, diagnostics, code, seen);
            }
        }
    }

    private static Uri ReadSchemaUri(string schemaText)
    {
        using var document = JsonDocument.Parse(schemaText);
        if (document.RootElement.TryGetProperty("$id", out var idElement)
            && idElement.ValueKind == JsonValueKind.String
            && Uri.TryCreate(idElement.GetString(), UriKind.Absolute, out var uri))
        {
            return uri;
        }

        throw new InvalidOperationException("Schema document must declare an absolute '$id'.");
    }

    private static string FindOperationSchemaDirectory()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            if (string.IsNullOrWhiteSpace(start))
            {
                continue;
            }

            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(directory.FullName, "definitions", "schemas", "operation");
                if (File.Exists(Path.Combine(candidate, "operation-definition.schema.json")))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException(
            "Unable to locate 'definitions/schemas/operation/operation-definition.schema.json'.");
    }

    private static OperationException InvalidDefinition(string message, string path) =>
        OperationException.WithDiagnostics(
            OperationErrorCodes.DefinitionInvalid,
            message,
            [new OperationDiagnostic(OperationErrorCodes.DefinitionInvalid, OperationDiagnosticSeverity.Error, path, message)],
            httpStatusCode: 422);
}
