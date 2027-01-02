using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;
using LowCodePlatform.Expressions.Engine.Functions;
using LowCodePlatform.Expressions.Engine.Dependency;
using LowCodePlatform.Expressions.Engine.Typing;
using LowCodePlatform.Expressions.Engine.Traversal;

namespace LowCodePlatform.Definition.Application.Validation;

/// <summary>
/// Validates the semantic envelope of ComputedFieldV2 metadata in entity schema 1.1.0.
/// Relationship resolution, type-environment construction and immutable dependency snapshots
/// remain separate publication responsibilities.
/// </summary>
public sealed class ComputedFieldDefinitionValidator : IDefinitionValidator
{
    private static readonly ComputedFieldV2ExpressionParser Parser = new();
    private static readonly ComputedFieldV2TypeChecker TypeChecker = new();
    private static readonly Lazy<IExpressionFunctionRegistry> Functions = new(
        () => JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault());

    public string Name => "computed_field";

    public Task<IReadOnlyList<Diagnostic>> ValidateAsync(
        DefinitionValidationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = new List<Diagnostic>();
        var entities = DefinitionValidationHelpers.OfType(context, DefinitionContractConstants.TypeEntity);
        foreach (var entity in entities)
        {
            var fields = DefinitionValidationHelpers.GetFields(entity);
            var typeEnvironment = new DefinitionExpressionTypeEnvironment(fields.Select(item => item.Field));
            foreach (var (index, field) in fields)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!field.TryGetProperty("computed", out var computed))
                    continue;

                var path = $"content.fields[{index}].computed";
                if (!string.Equals(entity.SchemaVersion, DefinitionContractConstants.ComputedEntitySchemaVersion, StringComparison.Ordinal))
                {
                    diagnostics.Add(Error(entity, path, "Computed fields require entity schema version 1.1.0."));
                    continue;
                }

                ValidateComputedField(entity, field, computed, path, typeEnvironment, diagnostics);
            }

            ValidateLocalDependencyGraphs(entity, fields.Select(item => item.Field).ToArray(), diagnostics);
        }

        return Task.FromResult<IReadOnlyList<Diagnostic>>(diagnostics);
    }

    private static void ValidateComputedField(
        DefinitionDocument entity,
        JsonElement field,
        JsonElement computed,
        string path,
        IExpressionTypeEnvironment typeEnvironment,
        List<Diagnostic> diagnostics)
    {
        var fieldId = ReadString(field, "field_id");
        var resultType = ReadString(field, "type");
        var computedFieldId = ReadString(computed, "field_id");
        var computedResultType = ReadString(computed, "result_type");
        if (string.IsNullOrWhiteSpace(fieldId)
            || !string.Equals(fieldId, computedFieldId, StringComparison.Ordinal))
        {
            diagnostics.Add(Error(entity, path + ".field_id", "Computed field_id must match its containing field_id."));
        }

        if (string.IsNullOrWhiteSpace(resultType)
            || !string.Equals(resultType, computedResultType, StringComparison.Ordinal))
        {
            diagnostics.Add(Error(entity, path + ".result_type", "Computed result_type must match the containing field type."));
        }

        if (!field.TryGetProperty("readonly", out var readOnly) || readOnly.ValueKind != JsonValueKind.True)
            diagnostics.Add(Error(entity, path, "Computed fields must be readonly and server-owned."));

        if (field.TryGetProperty("default", out _))
            diagnostics.Add(Error(entity, path, "Computed fields cannot declare a default value."));

        var modeName = ReadString(computed, "mode");
        var mode = modeName switch
        {
            "display" => ComputedFieldMode.Display,
            "business" => ComputedFieldMode.Business,
            _ => (ComputedFieldMode?)null
        };
        if (mode is null)
        {
            diagnostics.Add(Error(entity, path + ".mode", "Computed field mode is not enabled."));
            return;
        }

        if (!computed.TryGetProperty("expression", out var expression))
        {
            diagnostics.Add(Error(entity, path + ".expression", "Computed field expression is required."));
            return;
        }

        ExpressionNode parsed;
        try
        {
            parsed = Parser.Parse(expression, ExpressionParseOptions.ForComputedField(mode.Value));
        }
        catch (ExpressionParseException exception)
        {
            diagnostics.Add(Error(
                entity,
                path + ".expression",
                $"Computed expression is invalid ({exception.Code})."));
            return;
        }

        var actualDependencies = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            ExpressionNodeReferenceVisitor.Visit(
                parsed,
                ExpressionNodeTraversalBudget.ComputedFieldV2,
                onField: fieldReference => actualDependencies.Add(fieldReference.FieldId),
                onFieldPath: fieldPath => actualDependencies.Add(fieldPath.FieldId),
                onAggregate: aggregate =>
                {
                    if (aggregate.FieldId is not null)
                        actualDependencies.Add(aggregate.FieldId);
                });
        }
        catch (ExpressionParseException exception)
        {
            diagnostics.Add(Error(
                entity,
                path + ".expression",
                $"Computed expression exceeded its frozen traversal budget ({exception.Code})."));
            return;
        }

        var declaredDependencies = computed.TryGetProperty("dependencies", out var dependencies)
            && dependencies.ValueKind == JsonValueKind.Array
                ? dependencies.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()!)
                    .ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);

        if (!actualDependencies.SetEquals(declaredDependencies))
        {
            diagnostics.Add(Error(
                entity,
                path + ".dependencies",
                "Declared dependencies must exactly match the field references in the expression AST."));
        }

        if (fieldId is not null && actualDependencies.Contains(fieldId))
        {
            diagnostics.Add(Error(
                entity,
                path + ".dependencies",
                "A computed field cannot directly depend on itself."));
        }

        var typeCheck = TypeChecker.Check(
            parsed,
            typeEnvironment,
            Functions.Value,
            ExpressionParseOptions.ForComputedField(mode.Value));
        if (!typeCheck.IsValid)
        {
            diagnostics.Add(Error(
                entity,
                path + ".expression",
                "Computed expression failed static type validation."));
            return;
        }

        if (!typeEnvironment.TryGetFieldType(fieldId ?? string.Empty, out var expectedType)
            || expectedType is null
            || expectedType.Kind == ExpressionValueKind.Unknown
            || !IsResultTypeCompatible(typeCheck.ResultType, expectedType))
        {
            diagnostics.Add(Error(
                entity,
                path + ".result_type",
                "Computed expression result type is unsupported or does not match the containing field type and type configuration."));
        }
    }

    private static void ValidateLocalDependencyGraphs(
        DefinitionDocument entity,
        IReadOnlyList<JsonElement> fields,
        List<Diagnostic> diagnostics)
    {
        var knownFieldIds = new HashSet<string>(
            fields.Select(field => ReadString(field, "field_id"))
                .Where(fieldId => !string.IsNullOrWhiteSpace(fieldId))
                .Select(fieldId => fieldId!),
            StringComparer.Ordinal);
        var definitions = new List<ExpressionDependencyDefinition>();
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var field in fields)
        {
            if (!field.TryGetProperty("computed", out var computed)
                || ReadString(field, "field_id") is not { } fieldId
                || ReadString(computed, "mode") is not { } modeName
                || !computed.TryGetProperty("expression", out var expression))
                continue;

            var mode = modeName switch
            {
                "display" => ComputedFieldMode.Display,
                "business" => ComputedFieldMode.Business,
                _ => (ComputedFieldMode?)null
            };
            if (mode is null)
                continue;

            try
            {
                var parsed = Parser.Parse(expression, ExpressionParseOptions.ForComputedField(mode.Value));
                var version = computed.TryGetProperty("expression_version", out var versionElement)
                    && versionElement.TryGetInt32(out var parsedVersion)
                        ? parsedVersion
                        : 0;
                definitions.Add(new ExpressionDependencyDefinition(fieldId, mode.Value, parsed, version));
                paths[fieldId] = $"content.fields[{fieldId}].computed";
            }
            catch (ExpressionParseException)
            {
                // The field-level validator already reports the precise expression diagnostic.
            }
        }

        if (definitions.Count == 0)
            return;

        var builder = new ExpressionDependencyGraphBuilder();
        var resolver = new LocalOnlyDependencyReferenceResolver();
        foreach (var definition in definitions)
        {
            try
            {
                _ = builder.Build(
                    definition.FieldId,
                    definitions,
                    knownFieldIds,
                    resolver,
                    ExpressionDependencyBudget.ComputedFieldV2);
            }
            catch (ExpressionDependencyGraphException exception)
            {
                var code = string.Equals(
                    exception.Code,
                    ExpressionDependencyGraphErrorCodes.Cycle,
                    StringComparison.Ordinal)
                    ? DiagnosticCode.ComputedFieldDependencyCycle
                    : DiagnosticCode.ComputedFieldDependencyInvalid;
                diagnostics.Add(Error(
                    entity,
                    paths[definition.FieldId],
                    code == DiagnosticCode.ComputedFieldDependencyCycle
                        ? "Computed field dependency graph contains a cycle."
                        : "Computed field dependency could not be resolved within the current entity snapshot.",
                    code));
            }
        }
    }

    private sealed class LocalOnlyDependencyReferenceResolver : IExpressionDependencyReferenceResolver
    {
        public bool TryResolveFieldPath(
            IReadOnlyList<string> relationshipPath,
            string fieldId,
            out string dependencyFieldId)
        {
            dependencyFieldId = string.Empty;
            return false;
        }

        public bool TryResolveAggregate(
            ExpressionAggregateFunction function,
            string relationshipId,
            string? fieldId,
            out IReadOnlyList<string> dependencyFieldIds)
        {
            dependencyFieldIds = [];
            return false;
        }
    }

    private static bool IsResultTypeCompatible(
        ExpressionTypeDescriptor actual,
        ExpressionTypeDescriptor expected)
    {
        if (expected.Kind == ExpressionValueKind.Decimal && actual.Kind == ExpressionValueKind.Integer)
            return true;
        if (actual.Kind != expected.Kind)
            return false;
        if (expected.Kind == ExpressionValueKind.Money)
            return string.Equals(actual.Currency, expected.Currency, StringComparison.Ordinal);
        if (expected.Kind == ExpressionValueKind.Quantity)
            return string.Equals(actual.Unit, expected.Unit, StringComparison.Ordinal);
        return true;
    }

    private sealed class DefinitionExpressionTypeEnvironment : IExpressionTypeEnvironment
    {
        private readonly IReadOnlyDictionary<string, ExpressionTypeDescriptor> _fieldTypes;

        public DefinitionExpressionTypeEnvironment(IEnumerable<JsonElement> fields)
        {
            var types = new Dictionary<string, ExpressionTypeDescriptor>(StringComparer.Ordinal);
            foreach (var field in fields)
            {
                var id = ReadString(field, "field_id");
                if (!string.IsNullOrWhiteSpace(id))
                    types.TryAdd(id, CreateTypeDescriptor(field));
            }

            _fieldTypes = types;
        }

        public bool TryGetFieldType(string fieldId, out ExpressionTypeDescriptor? type) =>
            TryResolve(fieldId, out type);

        public bool TryGetFieldPathType(
            IReadOnlyList<string> relationshipPath,
            string fieldId,
            out ExpressionTypeDescriptor? type)
        {
            type = null;
            return false;
        }

        public bool TryGetAggregateType(
            ExpressionAggregateFunction function,
            string relationshipId,
            string? fieldId,
            out ExpressionTypeDescriptor? type)
        {
            type = null;
            return false;
        }

        public bool TryGetInputType(string path, out ExpressionTypeDescriptor? type)
        {
            type = null;
            return false;
        }

        public bool TryGetContextType(string name, out ExpressionTypeDescriptor? type)
        {
            type = null;
            return false;
        }

        private bool TryResolve(string fieldId, out ExpressionTypeDescriptor? type)
        {
            if (_fieldTypes.TryGetValue(fieldId, out var found))
            {
                type = found;
                return true;
            }

            type = null;
            return false;
        }

        private static ExpressionTypeDescriptor CreateTypeDescriptor(JsonElement field)
        {
            var typeName = ReadString(field, "type");
            var config = field.TryGetProperty("type_config", out var typeConfig)
                && typeConfig.ValueKind == JsonValueKind.Object
                    ? typeConfig
                    : default;
            string? ReadConfigString(string name) =>
                config.ValueKind == JsonValueKind.Object
                && config.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String
                    ? value.GetString()
                    : null;
            int? ReadConfigInt32(string name) =>
                config.ValueKind == JsonValueKind.Object
                && config.TryGetProperty(name, out var value)
                && value.TryGetInt32(out var number)
                    ? number
                    : null;

            return typeName switch
            {
                "string" or "phone" or "email" => ExpressionTypeDescriptor.String,
                "integer" => ExpressionTypeDescriptor.Integer,
                "decimal" => new ExpressionTypeDescriptor(
                    ExpressionValueKind.Decimal,
                    Precision: ReadConfigInt32("precision"),
                    Scale: ReadConfigInt32("scale")),
                "boolean" => ExpressionTypeDescriptor.Boolean,
                "date" => new ExpressionTypeDescriptor(ExpressionValueKind.Date),
                "datetime" => new ExpressionTypeDescriptor(ExpressionValueKind.DateTime),
                "uuid" => new ExpressionTypeDescriptor(ExpressionValueKind.Uuid),
                "enum" => new ExpressionTypeDescriptor(ExpressionValueKind.Enum),
                "reference" => new ExpressionTypeDescriptor(ExpressionValueKind.Reference),
                "money" => new ExpressionTypeDescriptor(
                    ExpressionValueKind.Money,
                    Currency: ReadConfigString("currency"),
                    Precision: ReadConfigInt32("precision"),
                    Scale: ReadConfigInt32("scale")),
                "quantity" => new ExpressionTypeDescriptor(
                    ExpressionValueKind.Quantity,
                    Unit: ReadConfigString("unit"),
                    Precision: ReadConfigInt32("precision"),
                    Scale: ReadConfigInt32("scale")),
                _ => ExpressionTypeDescriptor.Unknown
            };
        }
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static Diagnostic Error(DefinitionDocument entity, string path, string message, string? code = null) =>
        DefinitionValidationHelpers.Error(
            code ?? DiagnosticCode.ComputedFieldDefinitionInvalid,
            entity.DefinitionId,
            path,
            message,
            entity.DefinitionId);
}
