using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Api.Services;

/// <summary>
/// Resolves a frozen QueryDefinition and compiles its declared parameters into the
/// existing BQM request contract. A runtime binding is accepted only when the exact
/// query snapshot is referenced by the supplied immutable BusinessModule publication.
/// </summary>
public sealed class QueryBindingRuntime
{
    private const string SupportedBqmVersion = "bqm-1.0.0";
    private const int MaxCursorLength = 512;

    private static readonly JsonSerializerOptions RequestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private readonly IDefinitionRepository _definitions;
    private readonly IBusinessModulePublicationRepository _publications;
    private readonly IQueryRuntime _queryRuntime;

    public QueryBindingRuntime(
        IDefinitionRepository definitions,
        IBusinessModulePublicationRepository publications,
        IQueryRuntime queryRuntime)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _publications = publications ?? throw new ArgumentNullException(nameof(publications));
        _queryRuntime = queryRuntime ?? throw new ArgumentNullException(nameof(queryRuntime));
    }

    public async Task<QueryResultPage> ExecuteAsync(
        string applicationCode,
        JsonElement rawRequest,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentNullException.ThrowIfNull(principal);

        var request = DeserializeRequest(rawRequest);
        ValidateRequestIdentity(request);

        var query = await _definitions.GetPublishedAsync(
            applicationCode,
            DefinitionContractConstants.TypeQueryDefinition,
            request.QueryId,
            request.QueryVersion,
            cancellationToken).ConfigureAwait(false);
        if (!IsExactPublishedDefinition(
                query,
                applicationCode,
                DefinitionContractConstants.TypeQueryDefinition,
                request.QueryId,
                request.QueryVersion))
        {
            throw QueryException.NotFound(
                QueryErrorCodes.QueryDefinitionNotFound,
                $"Published QueryDefinition '{request.QueryId}@{request.QueryVersion}' was not found.");
        }

        var queryRecord = query!;
        var queryContent = queryRecord.Document.Content;
        var entityReference = GetObject(queryContent, "entity");
        var entityId = GetRequiredString(entityReference, "definition_id");
        var entityVersion = GetRequiredInt32(entityReference, "definition_version");
        var entityContentHash = GetRequiredString(entityReference, "content_hash");

        var entity = await _definitions.GetPublishedAsync(
            applicationCode,
            DefinitionContractConstants.TypeEntity,
            entityId,
            entityVersion,
            cancellationToken).ConfigureAwait(false);
        if (!IsExactPublishedDefinition(
                entity,
                applicationCode,
                DefinitionContractConstants.TypeEntity,
                entityId,
                entityVersion)
            || !string.Equals(entity!.ContentHash, entityContentHash, StringComparison.Ordinal))
        {
            throw QueryException.Unprocessable(
                QueryErrorCodes.QueryDefinitionSnapshotInvalid,
                $"QueryDefinition '{request.QueryId}@{request.QueryVersion}' no longer resolves to its exact published entity snapshot '{entityId}@{entityVersion}'.");
        }

        var publication = await _publications.GetPublicationAsync(
            request.ModulePublicationId,
            cancellationToken).ConfigureAwait(false);
        if (publication is null
            || !string.Equals(publication.ApplicationCode, applicationCode, StringComparison.Ordinal))
        {
            throw QueryException.NotFound(
                QueryErrorCodes.QueryModulePublicationNotFound,
                $"BusinessModule publication '{request.ModulePublicationId:D}' was not found for this application.");
        }

        var publicationRecord = publication!;
        if (!SnapshotReferencesQuery(
                publicationRecord.Snapshot,
                request.QueryId,
                request.QueryVersion,
                queryRecord.ContentHash))
        {
            throw QueryException.Forbidden(
                QueryErrorCodes.QueryBindingNotInModulePublication,
                $"QueryDefinition '{request.QueryId}@{request.QueryVersion}' is not bound by BusinessModule publication '{request.ModulePublicationId:D}'.");
        }

        var entityRecord = entity!;
        var compilerVersion = GetRequiredString(queryContent, "compiler_version");
        var runtimeVersion = GetRequiredString(queryContent, "runtime_version");
        if (!string.Equals(compilerVersion, SupportedBqmVersion, StringComparison.Ordinal)
            || !string.Equals(runtimeVersion, SupportedBqmVersion, StringComparison.Ordinal))
        {
            throw QueryException.Unprocessable(
                QueryErrorCodes.QueryDefinitionSnapshotInvalid,
                $"QueryDefinition compiler/runtime version must be '{SupportedBqmVersion}'.");
        }

        var parameterDefinitions = ReadParameterDefinitions(queryContent);
        var parameterValues = ValidateParameters(request.Parameters, parameterDefinitions);
        var filter = CompileFilter(queryContent, parameterDefinitions, parameterValues);
        var pagination = CompilePagination(queryContent, request.Pagination);
        var compiledRequest = CompileBqmRequest(
            request,
            entityId,
            entityVersion,
            queryContent,
            filter,
            pagination);

        var result = await _queryRuntime.QueryAsync(
            applicationCode,
            compiledRequest,
            principal,
            cancellationToken).ConfigureAwait(false);

        return result with
        {
            BindingSnapshot = new QueryBindingSnapshot(
                queryRecord.DefinitionId,
                queryRecord.Version,
                queryRecord.ContentHash,
                entityRecord.DefinitionId,
                entityRecord.Version,
                entityRecord.ContentHash,
                ComputeFieldSnapshotHash(entityRecord.Document.Content, queryContent),
                publicationRecord.PublicationId)
        };
    }

    private static QueryBindingRequest DeserializeRequest(JsonElement rawRequest)
    {
        if (rawRequest.ValueKind != JsonValueKind.Object)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Query binding request must be a JSON object.");
        }

        try
        {
            return JsonSerializer.Deserialize<QueryBindingRequest>(
                    rawRequest.GetRawText(),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)
                    {
                        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
                    })
                ?? throw new JsonException("Query binding request is empty.");
        }
        catch (JsonException exception)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                $"Query binding request is invalid: {exception.Message}");
        }
    }

    private static void ValidateRequestIdentity(QueryBindingRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.QueryId)
            || request.QueryId.Length > 150
            || !IsIdentifier(request.QueryId)
            || request.QueryVersion < 1
            || request.ModulePublicationId == Guid.Empty)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "query_id, positive query_version and module_publication_id are required.");
        }
    }

    private static bool IsExactPublishedDefinition(
        StoredDefinitionRecord? record,
        string applicationCode,
        string definitionType,
        string definitionId,
        int version) =>
        record is not null
        && record.ApplicationDbId != Guid.Empty
        && string.Equals(record.ApplicationId, applicationCode, StringComparison.Ordinal)
        && string.Equals(record.DefinitionType, definitionType, StringComparison.Ordinal)
        && string.Equals(record.DefinitionId, definitionId, StringComparison.Ordinal)
        && record.Version == version
        && string.Equals(record.Status, DefinitionLifecycleStatus.Published, StringComparison.Ordinal);

    private static bool SnapshotReferencesQuery(
        JsonElement snapshot,
        string queryId,
        int queryVersion,
        string queryContentHash)
    {
        if (snapshot.ValueKind != JsonValueKind.Object
            || !snapshot.TryGetProperty("bindings", out var bindings)
            || bindings.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var binding in bindings.EnumerateArray())
        {
            if (string.Equals(GetString(binding, "target_type"), "query_definition", StringComparison.Ordinal)
                && string.Equals(GetString(binding, "target_code"), queryId, StringComparison.Ordinal)
                && GetInt32(binding, "target_version") == queryVersion
                && string.Equals(GetString(binding, "target_artifact_hash"), queryContentHash, StringComparison.Ordinal)
                && GetInt32(binding, "mapping_version") == 1)
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyDictionary<string, ParameterDefinition> ReadParameterDefinitions(JsonElement queryContent)
    {
        var result = new Dictionary<string, ParameterDefinition>(StringComparer.Ordinal);
        var parameters = GetArray(queryContent, "parameters");
        foreach (var parameter in parameters.EnumerateArray())
        {
            var name = GetRequiredString(parameter, "name");
            var type = GetRequiredString(parameter, "type");
            var itemsType = GetString(parameter, "items_type");
            if ((type == "array" && itemsType is null) || (type != "array" && itemsType is not null))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryDefinitionSnapshotInvalid,
                    $"Query parameter '{name}' has an invalid items_type declaration.");
            }

            var definition = new ParameterDefinition(
                type,
                itemsType,
                GetRequiredBoolean(parameter, "required"));
            if (!result.TryAdd(name, definition))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryDefinitionSnapshotInvalid,
                    $"QueryDefinition declares duplicate parameter '{name}'.");
            }
        }

        return result;
    }

    private static IReadOnlyDictionary<string, JsonElement> ValidateParameters(
        IReadOnlyDictionary<string, JsonElement>? supplied,
        IReadOnlyDictionary<string, ParameterDefinition> definitions)
    {
        var values = supplied ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var suppliedName in values.Keys)
        {
            if (!definitions.ContainsKey(suppliedName))
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QueryParameterUndeclared,
                    $"Query parameter '{suppliedName}' is not declared by the frozen QueryDefinition.");
            }
        }

        foreach (var (name, definition) in definitions)
        {
            if (!values.TryGetValue(name, out var value))
            {
                if (definition.Required)
                {
                    throw QueryException.BadRequest(
                        QueryErrorCodes.QueryParameterMissing,
                        $"Required query parameter '{name}' is missing.");
                }

                continue;
            }

            if (!IsValidParameterValue(value, definition))
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QueryParameterInvalid,
                    $"Query parameter '{name}' does not match declared type '{definition.Type}'.");
            }
        }

        return values;
    }

    private static bool IsValidParameterValue(JsonElement value, ParameterDefinition definition)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return false;
        }

        if (definition.Type == "array")
        {
            if (value.ValueKind != JsonValueKind.Array || definition.ItemsType is null)
            {
                return false;
            }

            return value.EnumerateArray().All(item => IsValidScalarValue(item, definition.ItemsType));
        }

        return IsValidScalarValue(value, definition.Type);
    }

    private static bool IsValidScalarValue(JsonElement value, string type) =>
        type switch
        {
            "string" => value.ValueKind == JsonValueKind.String,
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
            "number" => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out _),
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "date" => value.ValueKind == JsonValueKind.String
                && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            "datetime" => value.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _),
            "uuid" => value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out _),
            _ => false
        };

    private static JsonElement? CompileFilter(
        JsonElement queryContent,
        IReadOnlyDictionary<string, ParameterDefinition> definitions,
        IReadOnlyDictionary<string, JsonElement> values)
    {
        var filterDefinition = GetObject(queryContent, "filter");
        var filterOperator = GetRequiredString(filterDefinition, "operator");
        var compiledConditions = new List<Dictionary<string, object?>>();
        foreach (var condition in GetArray(filterDefinition, "conditions").EnumerateArray())
        {
            var operation = GetRequiredString(condition, "operator");
            var compiledCondition = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["field_id"] = GetRequiredString(condition, "field_id"),
                ["operator"] = operation
            };

            if (operation is "is_null" or "is_not_null")
            {
                if (condition.TryGetProperty("parameter", out _))
                {
                    throw QueryException.Unprocessable(
                        QueryErrorCodes.QueryDefinitionSnapshotInvalid,
                        $"Null operator '{operation}' must not declare a parameter.");
                }

                compiledConditions.Add(compiledCondition);
                continue;
            }

            var parameterName = GetRequiredString(condition, "parameter");
            if (!definitions.ContainsKey(parameterName))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryDefinitionSnapshotInvalid,
                    $"Filter condition references undeclared parameter '{parameterName}'.");
            }

            if (!values.TryGetValue(parameterName, out var value))
            {
                if (GetBoolean(condition, "required") == true)
                {
                    throw QueryException.BadRequest(
                        QueryErrorCodes.QueryParameterMissing,
                        $"Filter parameter '{parameterName}' is required by the QueryDefinition.");
                }

                continue;
            }

            if (operation is "in" or "not_in" or "between")
            {
                compiledCondition["values"] = value;
            }
            else
            {
                compiledCondition["value"] = value;
            }

            compiledConditions.Add(compiledCondition);
        }

        if (compiledConditions.Count == 0)
        {
            return null;
        }

        return JsonSerializer.SerializeToElement(
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["operator"] = filterOperator,
                ["conditions"] = compiledConditions
            },
            RequestJsonOptions);
    }

    private static object CompilePagination(
        JsonElement queryContent,
        QueryBindingPaginationRequest? requested)
    {
        var definition = GetObject(queryContent, "pagination");
        var mode = GetRequiredString(definition, "mode");
        var defaultPageSize = GetRequiredInt32(definition, "default_page_size");
        var maxPageSize = GetRequiredInt32(definition, "max_page_size");
        var page = requested?.Page ?? 1;
        var pageSize = requested?.PageSize ?? defaultPageSize;
        var cursor = requested?.Cursor;

        if (page < 1
            || pageSize < 1
            || pageSize > maxPageSize
            || (mode == "offset" && cursor is not null)
            || (mode == "cursor" && (page > 1 || (cursor is not null && string.IsNullOrWhiteSpace(cursor))))
            || (cursor?.Length ?? 0) > MaxCursorLength)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryPaginationInvalid,
                "Pagination values exceed the frozen QueryDefinition bounds.");
        }

        return new
        {
            mode,
            page,
            page_size = pageSize,
            cursor
        };
    }

    private static JsonElement CompileBqmRequest(
        QueryBindingRequest binding,
        string entityId,
        int entityVersion,
        JsonElement queryContent,
        JsonElement? filter,
        object pagination)
    {
        var request = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["query_id"] = binding.QueryId,
            ["query_version"] = binding.QueryVersion,
            ["source"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["entity_id"] = entityId,
                ["entity_version"] = entityVersion
            },
            ["projection"] = GetArray(queryContent, "projection")
                .EnumerateArray()
                .Select(fieldId => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["field_id"] = fieldId.GetString()
                })
                .ToArray(),
            ["sort"] = GetArray(queryContent, "sort")
                .EnumerateArray()
                .Select(sort => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["field_id"] = GetRequiredString(sort, "field_id"),
                    ["direction"] = GetRequiredString(sort, "direction")
                })
                .ToArray(),
            ["pagination"] = pagination
        };

        if (filter is { } filterValue)
        {
            request["filter"] = filterValue;
        }

        return JsonSerializer.SerializeToElement(request, RequestJsonOptions);
    }

    private static string ComputeFieldSnapshotHash(JsonElement entityContent, JsonElement queryContent)
    {
        var referencedFields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in GetArray(queryContent, "projection").EnumerateArray())
        {
            if (field.ValueKind == JsonValueKind.String && field.GetString() is { } fieldId)
                referencedFields.Add(fieldId);
        }

        foreach (var sort in GetArray(queryContent, "sort").EnumerateArray())
        {
            if (GetString(sort, "field_id") is { } fieldId)
                referencedFields.Add(fieldId);
        }

        var conditions = GetArray(GetObject(queryContent, "filter"), "conditions");
        foreach (var condition in conditions.EnumerateArray())
        {
            if (GetString(condition, "field_id") is { } fieldId)
                referencedFields.Add(fieldId);
        }

        var fieldDefinitions = new List<object>();
        var systemFieldTypes = new Dictionary<string, string>(StringComparer.Ordinal)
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
        foreach (var (fieldId, fieldType) in systemFieldTypes.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            if (referencedFields.Contains(fieldId))
            {
                fieldDefinitions.Add(new { field_id = fieldId, type = fieldType, source = "system" });
            }
        }

        if (entityContent.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array)
        {
            fieldDefinitions.AddRange(fields.EnumerateArray()
                .Where(field => GetString(field, "field_id") is { } id && referencedFields.Contains(id))
                .OrderBy(field => GetString(field, "field_id"), StringComparer.Ordinal)
                .Select(field => (object)field.Clone()));
        }

        var canonical = JsonSerializer.Serialize(fieldDefinitions, RequestJsonOptions);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return "sha256:" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static JsonElement GetObject(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var value)
        && value.ValueKind == JsonValueKind.Object
            ? value
            : throw QueryException.Unprocessable(
                QueryErrorCodes.QueryDefinitionSnapshotInvalid,
                $"QueryDefinition is missing object '{propertyName}'.");

    private static JsonElement GetArray(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var value)
        && value.ValueKind == JsonValueKind.Array
            ? value
            : throw QueryException.Unprocessable(
                QueryErrorCodes.QueryDefinitionSnapshotInvalid,
                $"QueryDefinition is missing array '{propertyName}'.");

    private static string GetRequiredString(JsonElement element, string propertyName) =>
        GetString(element, propertyName)
        ?? throw QueryException.Unprocessable(
            QueryErrorCodes.QueryDefinitionSnapshotInvalid,
            $"QueryDefinition is missing string '{propertyName}'.");

    private static string? GetString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int GetRequiredInt32(JsonElement element, string propertyName) =>
        GetInt32(element, propertyName)
        ?? throw QueryException.Unprocessable(
            QueryErrorCodes.QueryDefinitionSnapshotInvalid,
            $"QueryDefinition is missing integer '{propertyName}'.");

    private static int? GetInt32(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var value)
        && value.TryGetInt32(out var result)
            ? result
            : null;

    private static bool? GetBoolean(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var value)
        && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static bool GetRequiredBoolean(JsonElement element, string propertyName) =>
        GetBoolean(element, propertyName)
        ?? throw QueryException.Unprocessable(
            QueryErrorCodes.QueryDefinitionSnapshotInvalid,
            $"QueryDefinition is missing boolean '{propertyName}'.");

    private static bool IsIdentifier(string value) =>
        value.Length > 0
        && value[0] is >= 'a' and <= 'z'
        && value.All(character => character is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');

    private sealed record ParameterDefinition(string Type, string? ItemsType, bool Required);
}
