using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.Api.Endpoints;

/// <summary>
/// Runs schema validation and the in-memory semantic validation pipeline for API
/// requests. Existing definitions are loaded through the repository abstraction so
/// endpoints never access the database directly.
/// </summary>
public sealed class DefinitionValidationCoordinator
{
    private static readonly JsonSerializerOptions DocumentSerializerOptions = new(JsonSerializerDefaults.General);

    private readonly IDefinitionSchemaValidator _schemaValidator;
    private readonly IDefinitionValidator _semanticValidator;
    private readonly IDefinitionRepository _definitions;
    private readonly IFieldTypeRegistry _fieldTypes;

    public DefinitionValidationCoordinator(
        IDefinitionSchemaValidator schemaValidator,
        IDefinitionValidator semanticValidator,
        IDefinitionRepository definitions,
        IFieldTypeRegistry fieldTypes)
    {
        _schemaValidator = schemaValidator;
        _semanticValidator = semanticValidator;
        _definitions = definitions;
        _fieldTypes = fieldTypes;
    }

    public ValidationResult ValidateSchema(JsonElement definition, string? expectedDefinitionType) =>
        _schemaValidator.Validate(definition, expectedDefinitionType);

    public async Task<ValidationResult> ValidateStoredAsync(
        StoredDefinitionRecord record,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        var element = JsonSerializer.SerializeToElement(record.Document, DocumentSerializerOptions);
        var schemaResult = _schemaValidator.Validate(element, record.DefinitionType);
        if (!schemaResult.Valid)
        {
            return schemaResult;
        }

        return await ValidateSemanticsAsync(record.ApplicationId, record.Document, cancellationToken).ConfigureAwait(false);
    }

    public Task<ValidationResult> ValidateCandidateAsync(
        string applicationId,
        DefinitionDocument candidate,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        ArgumentNullException.ThrowIfNull(candidate);
        return ValidateSemanticsAsync(applicationId, candidate, cancellationToken);
    }

    private async Task<ValidationResult> ValidateSemanticsAsync(
        string applicationId,
        DefinitionDocument candidate,
        CancellationToken cancellationToken)
    {
        var existing = await _definitions.ListAsync(applicationId, null, cancellationToken).ConfigureAwait(false);
        var contextDefinitions = new List<DefinitionDocument>(existing.Count + 1);

        foreach (var stored in existing)
        {
            if (string.Equals(stored.DefinitionType, candidate.DefinitionType, StringComparison.Ordinal)
                && string.Equals(stored.DefinitionId, candidate.DefinitionId, StringComparison.Ordinal))
            {
                continue;
            }

            contextDefinitions.Add(stored.Document);
        }

        contextDefinitions.Add(candidate);

        var context = new DefinitionValidationContext
        {
            ApplicationId = applicationId,
            Definitions = contextDefinitions,
            FieldTypes = _fieldTypes
        };

        var diagnostics = (await _semanticValidator.ValidateAsync(context, cancellationToken).ConfigureAwait(false)).ToList();
        if (string.Equals(candidate.DefinitionType, DefinitionContractConstants.TypeQueryDefinition, StringComparison.Ordinal))
        {
            diagnostics.AddRange(await ValidateQueryDefinitionAsync(applicationId, candidate, cancellationToken).ConfigureAwait(false));
        }

        return ValidationResult.FromDiagnostics(diagnostics);
    }

    private async Task<IReadOnlyList<Diagnostic>> ValidateQueryDefinitionAsync(
        string applicationId,
        DefinitionDocument candidate,
        CancellationToken cancellationToken)
    {
        var diagnostics = new List<Diagnostic>();
        var content = candidate.Content;
        if (content.ValueKind != JsonValueKind.Object
            || !content.TryGetProperty("entity", out var entityReference)
            || entityReference.ValueKind != JsonValueKind.Object)
        {
            return diagnostics;
        }

        var entityId = GetString(entityReference, "definition_id");
        var entityVersion = GetInt32(entityReference, "definition_version");
        var entityContentHash = GetString(entityReference, "content_hash");
        if (entityId is null || entityVersion is null || entityContentHash is null)
        {
            return diagnostics;
        }

        var entity = await _definitions.GetPublishedAsync(
            applicationId,
            DefinitionContractConstants.TypeEntity,
            entityId,
            entityVersion.Value,
            cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            diagnostics.Add(QueryDiagnostic(
                DiagnosticCode.QueryEntitySnapshotNotFound,
                candidate,
                "content.entity",
                $"Published entity snapshot '{entityId}@{entityVersion.Value}' does not exist.",
                entityId));
            return diagnostics;
        }

        if (!string.Equals(entity.ContentHash, entityContentHash, StringComparison.Ordinal))
        {
            diagnostics.Add(QueryDiagnostic(
                DiagnosticCode.QueryEntityContentHashMismatch,
                candidate,
                "content.entity.content_hash",
                $"Entity snapshot hash does not match the published '{entityId}@{entityVersion.Value}' content hash.",
                entityId));
            return diagnostics;
        }

        var fieldTypes = BuildQueryFieldTypeMap(entity.Document.Content);
        var parameters = new Dictionary<string, (string Type, string? ItemsType, bool Required)>(StringComparer.Ordinal);
        if (content.TryGetProperty("parameters", out var parameterArray)
            && parameterArray.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var parameter in parameterArray.EnumerateArray())
            {
                var name = GetString(parameter, "name");
                var type = GetString(parameter, "type");
                var itemsType = GetString(parameter, "items_type");
                var required = GetBoolean(parameter, "required") ?? false;
                if (name is null || type is null)
                {
                    index++;
                    continue;
                }

                if (!parameters.TryAdd(name, (type, itemsType, required)))
                {
                    diagnostics.Add(QueryDiagnostic(
                        DiagnosticCode.QueryParameterInvalid,
                        candidate,
                        $"content.parameters[{index}].name",
                        $"Query parameter '{name}' is declared more than once."));
                }
                index++;
            }
        }

        if (content.TryGetProperty("projection", out var projection)
            && projection.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in projection.EnumerateArray())
            {
                var fieldId = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                ValidateQueryFieldReference(fieldId, fieldTypes, candidate, $"content.projection[{index}]", diagnostics);
                index++;
            }
        }

        if (content.TryGetProperty("sort", out var sortArray)
            && sortArray.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var sort in sortArray.EnumerateArray())
            {
                var fieldId = GetString(sort, "field_id");
                ValidateQueryFieldReference(fieldId, fieldTypes, candidate, $"content.sort[{index}].field_id", diagnostics);
                index++;
            }
        }

        if (content.TryGetProperty("filter", out var filter)
            && filter.ValueKind == JsonValueKind.Object
            && filter.TryGetProperty("conditions", out var conditions)
            && conditions.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var condition in conditions.EnumerateArray())
            {
                var path = $"content.filter.conditions[{index}]";
                var fieldId = GetString(condition, "field_id");
                var parameterName = GetString(condition, "parameter");
                var operation = GetString(condition, "operator");
                if (!ValidateQueryFieldReference(fieldId, fieldTypes, candidate, $"{path}.field_id", diagnostics))
                {
                    index++;
                    continue;
                }

                if (operation is "is_null" or "is_not_null")
                {
                    if (parameterName is not null)
                    {
                        diagnostics.Add(QueryDiagnostic(
                            DiagnosticCode.QueryParameterInvalid,
                            candidate,
                            $"{path}.parameter",
                            $"Null operator '{operation}' must not declare a parameter."));
                    }

                    index++;
                    continue;
                }

                if (parameterName is null || !parameters.TryGetValue(parameterName, out var parameter))
                {
                    diagnostics.Add(QueryDiagnostic(
                        DiagnosticCode.QueryFilterParameterNotDeclared,
                        candidate,
                        $"{path}.parameter",
                        $"Filter parameter '{parameterName}' is not declared in content.parameters."));
                    index++;
                    continue;
                }

                var fieldType = fieldTypes[fieldId!];
                var expectedType = ToQueryParameterType(fieldType);
                var isArrayOperator = operation is "in" or "not_in" or "between";
                var compatible = isArrayOperator
                    ? parameter.Type == "array" && string.Equals(parameter.ItemsType, expectedType, StringComparison.Ordinal)
                    : string.Equals(parameter.Type, expectedType, StringComparison.Ordinal);
                if (!compatible)
                {
                    diagnostics.Add(QueryDiagnostic(
                        DiagnosticCode.QueryParameterTypeMismatch,
                        candidate,
                        $"{path}.parameter",
                        $"Parameter '{parameterName}' type is incompatible with field '{fieldId}' type '{fieldType}'."));
                }

                if (GetBoolean(condition, "required") == true && !parameter.Required)
                {
                    diagnostics.Add(QueryDiagnostic(
                        DiagnosticCode.QueryParameterInvalid,
                        candidate,
                        $"{path}.required",
                        $"Required filter condition references optional parameter '{parameterName}'."));
                }

                if ((operation is "contains" or "starts_with" or "ends_with") && fieldType != "string")
                {
                    diagnostics.Add(QueryDiagnostic(
                        DiagnosticCode.QueryParameterTypeMismatch,
                        candidate,
                        $"{path}.operator",
                        $"Operator '{operation}' is supported only for string fields."));
                }

                if ((operation is "gt" or "gte" or "lt" or "lte" or "between")
                    && fieldType is not ("integer" or "decimal" or "money" or "quantity" or "date" or "datetime"))
                {
                    diagnostics.Add(QueryDiagnostic(
                        DiagnosticCode.QueryParameterTypeMismatch,
                        candidate,
                        $"{path}.operator",
                        $"Operator '{operation}' is not supported for field type '{fieldType}'."));
                }

                index++;
            }
        }

        if (content.TryGetProperty("pagination", out var pagination)
            && pagination.ValueKind == JsonValueKind.Object)
        {
            var defaultPageSize = GetInt32(pagination, "default_page_size");
            var maxPageSize = GetInt32(pagination, "max_page_size");
            if (defaultPageSize is not null && maxPageSize is not null
                && (defaultPageSize > maxPageSize || maxPageSize > 200))
            {
                diagnostics.Add(QueryDiagnostic(
                    DiagnosticCode.QueryPaginationInvalid,
                    candidate,
                    "content.pagination",
                    "default_page_size cannot exceed max_page_size, and max_page_size cannot exceed 200."));
            }
        }

        if (!string.Equals(GetString(content, "compiler_version"), "bqm-1.0.0", StringComparison.Ordinal)
            || !string.Equals(GetString(content, "runtime_version"), "bqm-1.0.0", StringComparison.Ordinal))
        {
            diagnostics.Add(QueryDiagnostic(
                DiagnosticCode.QueryRuntimeVersionUnsupported,
                candidate,
                "content.runtime_version",
                "Only compiler/runtime version bqm-1.0.0 is supported by this platform build."));
        }

        return diagnostics;
    }

    private static Dictionary<string, string> BuildQueryFieldTypeMap(JsonElement entityContent)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["id"] = "uuid",
            ["application_id"] = "uuid",
            ["entity_id"] = "uuid",
            ["created_by"] = "uuid",
            ["created_at"] = "datetime",
            ["modified_by"] = "uuid",
            ["modified_at"] = "datetime",
            ["owner_department_id"] = "uuid",
            ["owner_user_id"] = "uuid",
            ["version"] = "integer",
            ["deleted_at"] = "datetime",
            ["deleted_by"] = "uuid"
        };

        if (entityContent.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
        {
            foreach (var field in fields.EnumerateArray())
            {
                var fieldId = GetString(field, "field_id");
                var fieldType = GetString(field, "type");
                if (fieldId is not null && fieldType is not null)
                {
                    result[fieldId] = fieldType;
                }
            }
        }

        return result;
    }

    private static bool ValidateQueryFieldReference(
        string? fieldId,
        IReadOnlyDictionary<string, string> fieldTypes,
        DefinitionDocument candidate,
        string path,
        ICollection<Diagnostic> diagnostics)
    {
        if (fieldId is not null && fieldTypes.ContainsKey(fieldId))
        {
            return true;
        }

        diagnostics.Add(QueryDiagnostic(
            DiagnosticCode.QueryFieldReferenceNotFound,
            candidate,
            path,
            $"Query references field '{fieldId}' which is not present in its exact entity snapshot."));
        return false;
    }

    private static string? ToQueryParameterType(string fieldType) =>
        fieldType switch
        {
            "string" or "enum" or "phone" or "email" => "string",
            "integer" => "integer",
            "decimal" or "money" or "quantity" => "number",
            "boolean" => "boolean",
            "date" => "date",
            "datetime" => "datetime",
            "uuid" or "reference" => "uuid",
            _ => null
        };

    private static string? GetString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? GetInt32(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var value)
        && value.TryGetInt32(out var result)
            ? result
            : null;

    private static bool? GetBoolean(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var value)
        && (value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.False)
            ? value.GetBoolean()
            : null;

    private static Diagnostic QueryDiagnostic(
        string code,
        DefinitionDocument candidate,
        string path,
        string message,
        string? relatedDefinitionId = null) =>
        new(
            code,
            DiagnosticSeverity.Error,
            candidate.DefinitionId,
            path,
            message,
            relatedDefinitionId);
}
