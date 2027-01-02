using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;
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

                ValidateComputedField(entity, field, computed, path, diagnostics);
            }
        }

        return Task.FromResult<IReadOnlyList<Diagnostic>>(diagnostics);
    }

    private static void ValidateComputedField(
        DefinitionDocument entity,
        JsonElement field,
        JsonElement computed,
        string path,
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
                new ExpressionNodeTraversalBudget(
                    ExpressionDependencyBudget.ComputedFieldV2.MaxExpressionDepth,
                    ExpressionDependencyBudget.ComputedFieldV2.MaxExpressionNodes),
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
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static Diagnostic Error(DefinitionDocument entity, string path, string message) =>
        DefinitionValidationHelpers.Error(
            DiagnosticCode.ComputedFieldDefinitionInvalid,
            entity.DefinitionId,
            path,
            message,
            entity.DefinitionId);
}
