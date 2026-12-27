using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Infrastructure.Persistence;
using LowCodePlatform.BusinessData.Infrastructure.Repositories;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.BusinessData.Infrastructure.Indexing;

/// <summary>
/// Controlled executor for compiled <see cref="StorageMapping.Indexes"/> definitions.
/// Callers can never supply table names, column names, SQL fragments, WHERE clauses or function
/// expressions: only whitelisted field identifiers from the compiled mapping are used to build the
/// fixed JSONB expression index DDL, and the physical index name is derived deterministically from
/// the mapping identity and index key. Every execution outcome (active or failed) is persisted
/// through <see cref="IStorageIndexRepository"/>.
/// </summary>
public sealed class PostgresStorageIndexCompiler : IStorageIndexCompiler
{
    private const string BtreeIndexType = "btree";
    private const string EntityScope = "entity";
    private const string IndexNamePrefix = "ix_br_";
    private const string InvalidIndexKeyPrefix = "ix_invalid_";
    private const int IndexNameHashLength = 24;
    private const int InvalidKeyHashLength = 24;
    private const int MaxDiagnosticInputLength = 200;
    private const string InvalidFieldPlaceholder = "invalid";

    private static readonly Regex IdentifierRegex = new(@"\A[a-z][a-z0-9_]{0,149}\z", RegexOptions.CultureInvariant);

    private readonly PostgresBusinessConnectionProvider _connections;
    private readonly IStorageIndexRepository _indexRepository;

    public PostgresStorageIndexCompiler(PostgresConnectionFactory connectionFactory)
        : this(connectionFactory, new PostgresStorageIndexRepository(connectionFactory))
    {
    }

    public PostgresStorageIndexCompiler(
        PostgresConnectionFactory connectionFactory,
        IStorageIndexRepository indexRepository)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(indexRepository);
        _connections = new PostgresBusinessConnectionProvider(connectionFactory);
        _indexRepository = indexRepository;
    }

    public PostgresStorageIndexCompiler(string connectionString)
        : this(connectionString, new PostgresStorageIndexRepository(connectionString))
    {
    }

    public PostgresStorageIndexCompiler(string connectionString, IStorageIndexRepository indexRepository)
    {
        ArgumentNullException.ThrowIfNull(indexRepository);
        _connections = new PostgresBusinessConnectionProvider(connectionString);
        _indexRepository = indexRepository;
    }

    public async Task<IReadOnlyList<StorageIndexRecord>> ApplyIndexesAsync(
        StorageMapping mapping,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        if (mapping.ApplicationId == Guid.Empty || mapping.EntityId == Guid.Empty || mapping.MappingId == Guid.Empty)
        {
            throw BusinessDataException.BadRequest(
                BusinessDataErrorCodes.StorageMappingInvalid,
                "Storage mapping must carry non-empty application_id, entity_id and mapping_id before indexes can be applied.");
        }

        var definitions = mapping.Indexes ?? [];
        if (definitions.Count == 0)
        {
            return [];
        }

        var budgetDiagnostic = ValidateIndexBudget(definitions);
        var results = new List<StorageIndexRecord>(definitions.Count);
        for (var ordinal = 0; ordinal < definitions.Count; ordinal++)
        {
            var definition = definitions[ordinal];
            var result = await ApplySingleAsync(mapping, definition, ordinal, budgetDiagnostic, cancellationToken)
                .ConfigureAwait(false);
            results.Add(result);
        }

        return results;
    }

    private async Task<StorageIndexRecord> ApplySingleAsync(
        StorageMapping mapping,
        StorageIndexDefinition? definition,
        int ordinal,
        string? budgetDiagnostic,
        CancellationToken cancellationToken)
    {
        var rawIndexKey = definition?.IndexKey;
        var rawFields = definition?.Fields;
        var indexType = definition?.IndexType ?? string.Empty;
        var isUnique = definition?.Unique ?? false;
        var scope = definition?.Scope ?? string.Empty;

        var planIndexKey = ResolvePlanIndexKey(mapping, rawIndexKey, ordinal, rawFields, isUnique);
        var safeIndexName = ComputeIndexName(mapping, planIndexKey, indexType, isUnique, rawFields);
        var planFieldIds = BuildPlanFieldIds(rawFields);

        var plan = new StorageIndexRecord(
            Id: Guid.Empty,
            ApplicationId: mapping.ApplicationId,
            EntityId: mapping.EntityId,
            MappingId: mapping.MappingId,
            IndexKey: planIndexKey,
            IndexName: safeIndexName,
            FieldIds: planFieldIds,
            IndexType: BtreeIndexType,
            IsUnique: isUnique,
            Status: StorageIndexStatus.Pending,
            DiagnosticCode: null,
            DiagnosticMessage: null,
            CreatedAt: DateTimeOffset.UtcNow,
            AppliedAt: null);

        var safeFields = new List<string>();
        var validationDiagnostic = budgetDiagnostic;
        if (validationDiagnostic is null)
        {
            validationDiagnostic = ValidateDefinition(mapping, definition, rawIndexKey, indexType, scope, safeFields);
        }

        if (validationDiagnostic is not null)
        {
            return await PersistFailureAsync(plan, validationDiagnostic, cancellationToken).ConfigureAwait(false);
        }

        var persistedPlan = await _indexRepository.UpsertPlanAsync(plan, cancellationToken).ConfigureAwait(false);

        if (isUnique)
        {
            var duplicateDiagnostic = await DetectDuplicateValuesAsync(
                mapping,
                safeIndexName,
                safeFields,
                cancellationToken).ConfigureAwait(false);
            if (duplicateDiagnostic is not null)
            {
                return await PersistFailureAsync(persistedPlan, duplicateDiagnostic, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        try
        {
            var ddl = BuildCreateIndexDdl(mapping, safeIndexName, safeFields, isUnique);
            await ExecuteDdlAsync(ddl, cancellationToken).ConfigureAwait(false);
            var appliedAt = DateTimeOffset.UtcNow;
            await _indexRepository.UpdateStatusAsync(
                persistedPlan.Id,
                StorageIndexStatus.Active,
                diagnosticCode: null,
                diagnosticMessage: null,
                appliedAt,
                cancellationToken).ConfigureAwait(false);
            return persistedPlan with
            {
                Status = StorageIndexStatus.Active,
                DiagnosticCode = null,
                DiagnosticMessage = null,
                AppliedAt = appliedAt
            };
        }
        catch (PostgresException exception)
        {
            var diagnosticMessage =
                $"Index DDL for '{safeIndexName}' failed with SQLSTATE {exception.SqlState}: {exception.MessageText}";
            return await PersistFailureAsync(persistedPlan, diagnosticMessage, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<StorageIndexRecord> PersistFailureAsync(
        StorageIndexRecord plan,
        string diagnosticMessage,
        CancellationToken cancellationToken)
    {
        var failedPlan = plan with
        {
            Status = StorageIndexStatus.Failed,
            DiagnosticCode = BusinessDataErrorCodes.IndexCreationFailed,
            DiagnosticMessage = diagnosticMessage,
            AppliedAt = null
        };
        return await _indexRepository.UpsertPlanAsync(failedPlan, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string?> DetectDuplicateValuesAsync(
        StorageMapping mapping,
        string safeIndexName,
        IReadOnlyList<string> safeFields,
        CancellationToken cancellationToken)
    {
        var columns = string.Join(", ", safeFields.Select(field => $"(data ->> '{field}')"));

        // PostgreSQL unique indexes default to NULLS DISTINCT: a row participates in uniqueness
        // only when every indexed expression is non-null. Duplicate detection must mirror that
        // exact semantics, otherwise composite indexes with partially-null tuples would be
        // falsely rejected.
        var allNonNullPredicate = string.Join(" AND ", safeFields.Select(field => $"(data ->> '{field}') IS NOT NULL"));
        var sql = $"""
            SELECT EXISTS (
                SELECT 1
                FROM business.business_record
                WHERE application_id = @application_id
                  AND entity_id = @entity_id
                  AND deleted_at IS NULL
                  AND {allNonNullPredicate}
                GROUP BY {columns}
                HAVING COUNT(*) > 1
            )
            """;

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = mapping.ApplicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = mapping.EntityId });
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (result is not true)
        {
            return null;
        }

        return $"Unique index '{safeIndexName}' cannot be created because duplicate values exist for field(s): " +
               $"{string.Join(", ", safeFields)}.";
    }

    private async Task ExecuteDdlAsync(string ddl, CancellationToken cancellationToken)
    {
        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(ddl, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string BuildCreateIndexDdl(
        StorageMapping mapping,
        string safeIndexName,
        IReadOnlyList<string> safeFields,
        bool isUnique)
    {
        var columns = string.Join(", ", safeFields.Select(field => $"(data ->> '{field}')"));
        var uniqueKeyword = isUnique ? "UNIQUE " : string.Empty;
        var applicationId = mapping.ApplicationId.ToString("D");
        var entityId = mapping.EntityId.ToString("D");
        return $"CREATE {uniqueKeyword}INDEX IF NOT EXISTS {safeIndexName} ON business.business_record ({columns}) " +
               $"WHERE application_id = '{applicationId}' AND entity_id = '{entityId}' AND deleted_at IS NULL;";
    }

    private static string? ValidateIndexBudget(IReadOnlyList<StorageIndexDefinition> definitions)
    {
        if (definitions.Count > BusinessDataContractConstants.MaxIndexesPerEntity)
        {
            return $"Mapping declares {definitions.Count} indexes, exceeding the maximum of " +
                   $"{BusinessDataContractConstants.MaxIndexesPerEntity}.";
        }

        var uniqueCount = definitions.Count(definition => definition?.Unique == true);
        if (uniqueCount > BusinessDataContractConstants.MaxUniqueIndexesPerEntity)
        {
            return $"Mapping declares {uniqueCount} unique indexes, exceeding the maximum of " +
                   $"{BusinessDataContractConstants.MaxUniqueIndexesPerEntity}.";
        }

        return null;
    }

    private static string? ValidateDefinition(
        StorageMapping mapping,
        StorageIndexDefinition? definition,
        string? rawIndexKey,
        string indexType,
        string scope,
        List<string> safeFields)
    {
        if (definition is null)
        {
            return "Index definition is missing.";
        }

        if (!IsValidIdentifier(rawIndexKey))
        {
            return $"Index key '{Truncate(rawIndexKey)}' must match ^[a-z][a-z0-9_]{{0,149}}$.";
        }

        if (!string.Equals(indexType, BtreeIndexType, StringComparison.Ordinal))
        {
            return $"Index type '{Truncate(indexType)}' is not supported; only 'btree' is allowed.";
        }

        if (!string.Equals(scope, EntityScope, StringComparison.Ordinal))
        {
            return $"Index scope '{Truncate(scope)}' is not supported; only 'entity' is allowed.";
        }

        var fields = definition.Fields;
        if (fields is null || fields.Count == 0)
        {
            return "Index must declare at least one field.";
        }

        if (fields.Count > BusinessDataContractConstants.MaxFieldsPerIndex)
        {
            return $"Index declares {fields.Count} fields, exceeding the maximum of " +
                   $"{BusinessDataContractConstants.MaxFieldsPerIndex}.";
        }

        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fieldId in fields)
        {
            if (!IsValidIdentifier(fieldId))
            {
                return $"Index field '{Truncate(fieldId)}' must match ^[a-z][a-z0-9_]{{0,149}}$.";
            }

            if (mapping.Fields is null
                || !mapping.Fields.TryGetValue(fieldId, out var fieldMapping)
                || fieldMapping is null)
            {
                return $"Index field '{fieldId}' does not exist in the compiled storage mapping.";
            }

            if (!string.Equals(fieldMapping.FieldId, fieldId, StringComparison.Ordinal))
            {
                return $"Index field '{fieldId}' does not match mapping field_id '{Truncate(fieldMapping.FieldId)}'.";
            }

            if (fieldMapping.JsonPath is not { Count: 1 })
            {
                return $"Index field '{fieldId}' must map to exactly one json_path segment.";
            }

            var jsonPath = fieldMapping.JsonPath[0];
            if (!IsValidIdentifier(jsonPath))
            {
                return $"Index field '{fieldId}' json_path '{Truncate(jsonPath)}' must match ^[a-z][a-z0-9_]{{0,149}}$.";
            }

            if (!seenPaths.Add(jsonPath))
            {
                return $"Index field '{fieldId}' duplicates json_path '{jsonPath}'.";
            }

            safeFields.Add(jsonPath);
        }

        return null;
    }

    private static string ResolvePlanIndexKey(
        StorageMapping mapping,
        string? rawIndexKey,
        int ordinal,
        IReadOnlyList<string>? fields,
        bool isUnique)
    {
        if (IsValidIdentifier(rawIndexKey))
        {
            return rawIndexKey!;
        }

        var fieldSeed = fields is null ? string.Empty : string.Join(",", fields);
        var seed =
            $"{mapping.ApplicationId:D}|{mapping.EntityId:D}|{ordinal}|{rawIndexKey ?? string.Empty}|{fieldSeed}|{isUnique}";
        return InvalidIndexKeyPrefix + HashHex(seed, InvalidKeyHashLength);
    }

    private static string ComputeIndexName(
        StorageMapping mapping,
        string planIndexKey,
        string indexType,
        bool isUnique,
        IReadOnlyList<string>? fields)
    {
        var fieldSeed = fields is null ? string.Empty : string.Join(",", fields);
        var seed =
            $"{mapping.ApplicationId:D}|{mapping.EntityId:D}|{planIndexKey}|{indexType}|{(isUnique ? "unique" : "non_unique")}|{fieldSeed}";
        return IndexNamePrefix + HashHex(seed, IndexNameHashLength);
    }

    private static List<string> BuildPlanFieldIds(IReadOnlyList<string>? fields)
    {
        if (fields is null || fields.Count == 0)
        {
            return [InvalidFieldPlaceholder];
        }

        var result = new List<string>(fields.Count);
        foreach (var field in fields)
        {
            result.Add(field ?? string.Empty);
        }

        return result;
    }

    private static bool IsValidIdentifier(string? value) =>
        !string.IsNullOrEmpty(value) && IdentifierRegex.IsMatch(value);

    private static string HashHex(string value, int length)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        var hex = Convert.ToHexString(hash).ToLowerInvariant();
        return hex[..length];
    }

    private static string Truncate(string? value, int maxLength = MaxDiagnosticInputLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= maxLength ? value : value[..maxLength] + "...";
    }
}
