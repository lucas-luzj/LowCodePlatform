using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Application.Compilation;
using LowCodePlatform.Query.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Query.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL implementation of <see cref="IQueryExecutor"/>. Executes the parameterized SQL
/// produced by the query compilers with a forced command timeout, maps PostgreSQL statement
/// timeouts (<c>57014</c>) to <see cref="QueryException.Timeout"/>, enforces the global
/// <see cref="QueryContractConstants.MaxResultRows"/> cap, trims cursor lookahead rows and
/// produces the opaque <c>next_cursor</c> for keyset pagination.
/// </summary>
public sealed class PostgresQueryExecutor : IQueryExecutor
{
    private const int BaseColumnCount = 3;
    private const int ColumnsPerProjectRelation = 3;
    private const string TimeoutSqlState = "57014";

    private static readonly Regex ParameterReferencePattern =
        new(@"@([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly IReadOnlySet<string> ExtraSystemSortColumns =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "created_by",
            "created_at",
            "modified_by",
            "modified_at",
            "owner_user_id",
            "owner_department_id",
            "version"
        };

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;
    private readonly IQueryCursorProtector _cursorProtector;

    public PostgresQueryExecutor(PostgresConnectionFactory connectionFactory, IQueryCursorProtector cursorProtector)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(cursorProtector);
        _openConnection = connectionFactory.OpenConnectionAsync;
        _cursorProtector = cursorProtector;
    }

    public PostgresQueryExecutor(string connectionString, IQueryCursorProtector cursorProtector)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Connection string must not be empty.", nameof(connectionString));
        }

        ArgumentNullException.ThrowIfNull(cursorProtector);
        _cursorProtector = cursorProtector;

        _openConnection = async cancellationToken =>
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        };
    }

    public async Task<QueryResultPage> ExecuteListAsync(
        CompiledSqlCommand command,
        ValidatedQueryPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(plan);

        var isCursor = string.Equals(
            plan.PaginationMode,
            QueryContractConstants.PaginationCursor,
            StringComparison.Ordinal);
        var projectNodes = CollectProjectRelations(plan);

        var rawRows = new List<RawRow>();
        long? totalCount = null;

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        try
        {
            await using (var npgsqlCommand = CreateCommand(command.Sql, command, connection))
            {
                await using var reader = await npgsqlCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                var expectedColumns = BaseColumnCount + (projectNodes.Count * ColumnsPerProjectRelation);
                if (reader.FieldCount < expectedColumns)
                {
                    throw new InvalidOperationException(
                        $"Query result exposes {reader.FieldCount} columns but {expectedColumns} were expected.");
                }

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (rawRows.Count >= QueryContractConstants.MaxResultRows)
                    {
                        break;
                    }

                    var id = reader.GetGuid(0);
                    var version = reader.GetInt64(1);
                    var data = reader.IsDBNull(2)
                        ? new Dictionary<string, JsonElement?>(StringComparer.Ordinal)
                        : ParseJsonObject(reader.GetString(2));

                    Dictionary<string, IReadOnlyDictionary<string, JsonElement?>?>? relations = null;
                    if (projectNodes.Count > 0)
                    {
                        relations = new Dictionary<string, IReadOnlyDictionary<string, JsonElement?>?>(StringComparer.Ordinal);
                        for (var index = 0; index < projectNodes.Count; index++)
                        {
                            var baseOrdinal = BaseColumnCount + (index * ColumnsPerProjectRelation);
                            var node = projectNodes[index];
                            if (reader.IsDBNull(baseOrdinal))
                            {
                                relations[node.Path] = null;
                                continue;
                            }

                            var relationData = reader.IsDBNull(baseOrdinal + 2)
                                ? new Dictionary<string, JsonElement?>(StringComparer.Ordinal)
                                : ParseJsonObject(reader.GetString(baseOrdinal + 2));
                            relations[node.Path] = relationData;
                        }
                    }

                    rawRows.Add(new RawRow(id, version, data, relations));
                }
            }

            if (!isCursor && !string.IsNullOrWhiteSpace(command.CountSql))
            {
                await using var countCommand = CreateCommand(command.CountSql!, command, connection);
                var scalar = await countCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                totalCount = scalar is null or DBNull
                    ? 0L
                    : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
            }
        }
        catch (PostgresException exception) when (string.Equals(exception.SqlState, TimeoutSqlState, StringComparison.Ordinal))
        {
            throw QueryException.Timeout("The query exceeded the configured timeout.", exception);
        }
        catch (TimeoutException exception)
        {
            throw QueryException.Timeout("The query exceeded the configured timeout.", exception);
        }
        catch (NpgsqlException exception) when (exception.InnerException is TimeoutException)
        {
            throw QueryException.Timeout("The query exceeded the configured timeout.", exception);
        }

        if (isCursor)
        {
            var hasMore = rawRows.Count > plan.PageSize;
            var pageRows = hasMore
                ? rawRows.GetRange(0, plan.PageSize)
                : rawRows;
            if (pageRows.Count > plan.PageSize)
            {
                pageRows = pageRows.GetRange(0, plan.PageSize);
            }

            string? nextCursor = null;
            if (hasMore && pageRows.Count > 0)
            {
                nextCursor = await BuildNextCursorAsync(
                    connection,
                    plan,
                    pageRows[^1],
                    cancellationToken,
                    _cursorProtector).ConfigureAwait(false);
            }

            return new QueryResultPage(
                Items: pageRows.Select(static row => row.ToResultRow()).ToList(),
                Page: plan.Page,
                PageSize: plan.PageSize,
                TotalCount: null,
                NextCursor: nextCursor,
                HasMore: hasMore);
        }

        var offset = ((long)plan.Page - 1L) * plan.PageSize;
        var pageHasMore = totalCount is { } count && offset + rawRows.Count < count;
        return new QueryResultPage(
            Items: rawRows.Select(static row => row.ToResultRow()).ToList(),
            Page: plan.Page,
            PageSize: plan.PageSize,
            TotalCount: totalCount,
            NextCursor: null,
            HasMore: pageHasMore);
    }

    public async Task<AggregateQueryResult> ExecuteAggregateAsync(
        CompiledSqlCommand command,
        ValidatedQueryPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(plan);

        var aggregateAliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var aggregate in plan.Aggregates)
        {
            if (aggregate is not null && !string.IsNullOrEmpty(aggregate.Alias))
            {
                aggregateAliases.Add(aggregate.Alias);
            }
        }

        var rows = new List<AggregateResultRow>();
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var npgsqlCommand = CreateCommand(command.Sql, command, connection);
            await using var reader = await npgsqlCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var columnCount = reader.FieldCount;
            var columnNames = new string[columnCount];
            for (var index = 0; index < columnCount; index++)
            {
                columnNames[index] = reader.GetName(index);
            }

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (rows.Count >= QueryContractConstants.MaxResultRows)
                {
                    break;
                }

                var keys = new Dictionary<string, JsonElement?>(StringComparer.Ordinal);
                var values = new Dictionary<string, JsonElement?>(StringComparer.Ordinal);
                for (var index = 0; index < columnCount; index++)
                {
                    var name = columnNames[index];
                    var value = reader.IsDBNull(index) ? null : ToJsonElement(reader.GetValue(index));
                    if (aggregateAliases.Contains(name))
                    {
                        values[name] = value;
                    }
                    else
                    {
                        keys[name] = value;
                    }
                }

                rows.Add(new AggregateResultRow(keys, values));
            }
        }
        catch (PostgresException exception) when (string.Equals(exception.SqlState, TimeoutSqlState, StringComparison.Ordinal))
        {
            throw QueryException.Timeout("The query exceeded the configured timeout.", exception);
        }
        catch (TimeoutException exception)
        {
            throw QueryException.Timeout("The query exceeded the configured timeout.", exception);
        }
        catch (NpgsqlException exception) when (exception.InnerException is TimeoutException)
        {
            throw QueryException.Timeout("The query exceeded the configured timeout.", exception);
        }

        return new AggregateQueryResult(rows, rows.Count);
    }

    private static async Task<string> BuildNextCursorAsync(
        NpgsqlConnection connection,
        ValidatedQueryPlan plan,
        RawRow lastRow,
        CancellationToken cancellationToken,
        IQueryCursorProtector cursorProtector)
    {
        var sort = BuildEffectiveSort(plan);
        var systemSortFields = new List<string>();
        foreach (var item in sort)
        {
            if (plan.Fields.TryGetValue(item.FieldId, out var metadata)
                && metadata.IsSystemField
                && !string.Equals(item.FieldId, "id", StringComparison.Ordinal)
                && !string.Equals(item.FieldId, "version", StringComparison.Ordinal)
                && ExtraSystemSortColumns.Contains(item.FieldId)
                && !systemSortFields.Contains(item.FieldId, StringComparer.Ordinal))
            {
                systemSortFields.Add(item.FieldId);
            }
        }

        Dictionary<Guid, Dictionary<string, string?>>? extraSystemValues = null;
        if (systemSortFields.Count > 0)
        {
            extraSystemValues = await LoadSystemSortValuesAsync(
                connection,
                plan,
                lastRow.Id,
                systemSortFields,
                cancellationToken).ConfigureAwait(false);
        }

        var sortKeys = new List<string>(sort.Count);
        var values = new List<string?>(sort.Count);
        foreach (var item in sort)
        {
            sortKeys.Add(item.FieldId + ":" + item.Direction);
            values.Add(ExtractCursorValue(lastRow, item.FieldId, plan.Fields, extraSystemValues));
        }

        return cursorProtector.Encode(new QueryCursorPayload(sortKeys, values, QueryCursorBinding.Compute(plan)));
    }

    private static IReadOnlyList<SortSpec> BuildEffectiveSort(ValidatedQueryPlan plan)
    {
        var sort = new List<SortSpec>();
        foreach (var item in plan.Sort)
        {
            if (item is not null)
            {
                sort.Add(item);
            }
        }

        if (sort.Count == 0)
        {
            sort.Add(new SortSpec("modified_at", "desc"));
        }

        if (!sort.Any(static item => string.Equals(item.FieldId, "id", StringComparison.Ordinal)))
        {
            sort.Add(new SortSpec("id", "asc"));
        }

        return sort;
    }

    private static string? ExtractCursorValue(
        RawRow row,
        string fieldId,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields,
        IReadOnlyDictionary<Guid, Dictionary<string, string?>>? extraSystemValues)
    {
        if (string.Equals(fieldId, "id", StringComparison.Ordinal))
        {
            return row.Id.ToString("D");
        }

        if (string.Equals(fieldId, "version", StringComparison.Ordinal))
        {
            return row.Version.ToString(CultureInfo.InvariantCulture);
        }

        fields.TryGetValue(fieldId, out var metadata);
        if (metadata is { IsSystemField: true })
        {
            if (extraSystemValues is not null
                && extraSystemValues.TryGetValue(row.Id, out var systemValues)
                && systemValues.TryGetValue(fieldId, out var systemValue))
            {
                return systemValue;
            }

            return null;
        }

        if (!row.Data.TryGetValue(fieldId, out var element) || element is null)
        {
            return null;
        }

        var value = element.Value;
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        var logicalType = metadata?.LogicalType;
        if (string.Equals(logicalType, "money", StringComparison.Ordinal))
        {
            return ReadObjectMember(value, "amount");
        }

        if (string.Equals(logicalType, "quantity", StringComparison.Ordinal))
        {
            return ReadObjectMember(value, "value");
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();
            if (string.Equals(logicalType, "datetime", StringComparison.Ordinal)
                && DateTimeOffset.TryParse(
                    text,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out var timestamp))
            {
                return timestamp.ToString("O", CultureInfo.InvariantCulture);
            }

            return text;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => value.GetRawText()
        };
    }

    private static string? ReadObjectMember(JsonElement value, string memberName)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(memberName, out var member))
        {
            return null;
        }

        return member.ValueKind switch
        {
            JsonValueKind.String => member.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => member.GetRawText()
        };
    }

    private static async Task<Dictionary<Guid, Dictionary<string, string?>>> LoadSystemSortValuesAsync(
        NpgsqlConnection connection,
        ValidatedQueryPlan plan,
        Guid recordId,
        IReadOnlyList<string> fieldIds,
        CancellationToken cancellationToken)
    {
        var selectParts = new List<string> { "id" };
        var expressions = new List<string>(fieldIds.Count);
        foreach (var fieldId in fieldIds)
        {
            var columnExpression = fieldId switch
            {
                "created_by" => "created_by",
                "created_at" => "created_at",
                "modified_by" => "modified_by",
                "modified_at" => "modified_at",
                "owner_user_id" => "owner_user_id",
                "owner_department_id" => "owner_department_id",
                _ => null
            };
            if (columnExpression is null)
            {
                continue;
            }

            selectParts.Add(columnExpression);
            expressions.Add(fieldId);
        }

        var result = new Dictionary<Guid, Dictionary<string, string?>>();
        if (expressions.Count == 0)
        {
            return result;
        }

        var sql =
            $"SELECT {string.Join(", ", selectParts)} FROM business.business_record " +
            "WHERE application_id = @application_id AND entity_id = @entity_id AND id = @record_id";

        await using var command = new NpgsqlCommand(sql, connection)
        {
            CommandTimeout = QueryContractConstants.QueryTimeoutSeconds
        };
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = plan.ApplicationDbId });
        command.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Uuid) { Value = plan.EntityDbId });
        command.Parameters.Add(new NpgsqlParameter("record_id", NpgsqlDbType.Uuid) { Value = recordId });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return result;
        }

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var index = 0; index < expressions.Count; index++)
        {
            var fieldId = expressions[index];
            var ordinal = index + 1;
            if (reader.IsDBNull(ordinal))
            {
                values[fieldId] = null;
                continue;
            }

            values[fieldId] = fieldId switch
            {
                "created_at" or "modified_at" => FormatTimestamp(reader.GetValue(ordinal)),
                _ => FormatUuidValue(reader.GetValue(ordinal))
            };
        }

        result[recordId] = values;
        return result;
    }

    private static string? FormatTimestamp(object? value) => value switch
    {
        null or DBNull => null,
        DateTimeOffset offset => offset.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        DateTime dateTime => NormalizeDateTime(dateTime).ToString("O", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)
    };

    private static DateTimeOffset NormalizeDateTime(DateTime dateTime) => dateTime.Kind switch
    {
        DateTimeKind.Utc => new DateTimeOffset(dateTime),
        DateTimeKind.Local => new DateTimeOffset(dateTime.ToUniversalTime()),
        _ => new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc))
    };

    private static string? FormatUuidValue(object? value) => value switch
    {
        null or DBNull => null,
        Guid guid => guid.ToString("D"),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)
    };

    private static List<ProjectRelationNode> CollectProjectRelations(ValidatedQueryPlan plan)
    {
        var aliasMap = QuerySqlCompiler.GetRelationshipAliasMap(plan);
        var result = new List<ProjectRelationNode>();
        WalkProjectRelations(plan.Relationships, parentPath: null, aliasMap, result);
        return result;
    }

    private static void WalkProjectRelations(
        IReadOnlyList<QueryRelationshipPlan> relationships,
        string? parentPath,
        IReadOnlyDictionary<string, string> aliasMap,
        List<ProjectRelationNode> result)
    {
        foreach (var relationship in relationships)
        {
            if (relationship is null)
            {
                continue;
            }

            if (!string.Equals(relationship.Mode, QueryContractConstants.RelationModeProject, StringComparison.Ordinal))
            {
                // EXISTS relations (and anything nested below them) never add SELECT columns.
                continue;
            }

            var path = parentPath is null ? relationship.Alias : parentPath + "." + relationship.Alias;
            if (!aliasMap.TryGetValue(path, out var alias))
            {
                throw new InvalidOperationException(
                    $"No SQL alias was assigned to project relationship '{path}'.");
            }

            result.Add(new ProjectRelationNode(path, alias));
            WalkProjectRelations(relationship.Children, path, aliasMap, result);
        }
    }

    private static NpgsqlCommand CreateCommand(string sql, CompiledSqlCommand command, NpgsqlConnection connection)
    {
        var npgsqlCommand = new NpgsqlCommand(sql, connection)
        {
            CommandTimeout = command.TimeoutSeconds
        };

        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in ParameterReferencePattern.Matches(sql))
        {
            referenced.Add(match.Groups[1].Value);
        }

        foreach (var parameter in command.Parameters)
        {
            var name = parameter.Name.StartsWith('@') ? parameter.Name[1..] : parameter.Name;
            if (!referenced.Contains(name))
            {
                continue;
            }

            var npgsqlParameter = new NpgsqlParameter(name, ResolveDbType(parameter))
            {
                Value = ConvertParameterValue(parameter.Value)
            };
            npgsqlCommand.Parameters.Add(npgsqlParameter);
        }

        return npgsqlCommand;
    }

    private static object ConvertParameterValue(object? value)
    {
        return value switch
        {
            null => DBNull.Value,
            DateTimeOffset offset => offset.ToUniversalTime().UtcDateTime,
            Guid[] array => array,
            _ => value
        };
    }

    private static NpgsqlDbType ResolveDbType(CompiledSqlParameter parameter)
    {
        var hint = parameter.DbTypeHint;
        if (!string.IsNullOrWhiteSpace(hint))
        {
            switch (hint)
            {
                case "uuid":
                    return NpgsqlDbType.Uuid;
                case "uuid[]":
                    return NpgsqlDbType.Array | NpgsqlDbType.Uuid;
                case "text":
                    return NpgsqlDbType.Text;
                case "numeric":
                    return NpgsqlDbType.Numeric;
                case "integer":
                    return NpgsqlDbType.Integer;
                case "bigint":
                    return NpgsqlDbType.Bigint;
                case "boolean":
                    return NpgsqlDbType.Boolean;
                case "timestamptz":
                    return NpgsqlDbType.TimestampTz;
            }
        }

        return parameter.Value switch
        {
            Guid => NpgsqlDbType.Uuid,
            Guid[] => NpgsqlDbType.Array | NpgsqlDbType.Uuid,
            bool => NpgsqlDbType.Boolean,
            int => NpgsqlDbType.Integer,
            long => NpgsqlDbType.Bigint,
            decimal => NpgsqlDbType.Numeric,
            DateTime or DateTimeOffset => NpgsqlDbType.TimestampTz,
            string => NpgsqlDbType.Text,
            _ => NpgsqlDbType.Text
        };
    }

    private static Dictionary<string, JsonElement?> ParseJsonObject(string json)
    {
        var result = new Dictionary<string, JsonElement?>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var property in document.RootElement.EnumerateObject())
        {
            result[property.Name] = property.Value.Clone();
        }

        return result;
    }

    private static JsonElement? ToJsonElement(object? value)
    {
        switch (value)
        {
            case null:
            case DBNull:
                return null;
            case JsonElement element:
                return element.Clone();
            case string text:
                return JsonSerializer.SerializeToElement(text);
            case bool boolean:
                return JsonSerializer.SerializeToElement(boolean);
            case int integer:
                return JsonSerializer.SerializeToElement(integer);
            case long longValue:
                return JsonSerializer.SerializeToElement(longValue);
            case short shortValue:
                return JsonSerializer.SerializeToElement(shortValue);
            case decimal decimalValue:
                return JsonSerializer.SerializeToElement(decimalValue);
            case Guid guid:
                return JsonSerializer.SerializeToElement(guid.ToString("D"));
            case DateTimeOffset offset:
                return JsonSerializer.SerializeToElement(offset.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            case DateTime dateTime:
                return JsonSerializer.SerializeToElement(NormalizeDateTime(dateTime).ToString("O", CultureInfo.InvariantCulture));
            default:
                return JsonSerializer.SerializeToElement(Convert.ToString(value, CultureInfo.InvariantCulture));
        }
    }

    private sealed record ProjectRelationNode(string Path, string Alias);

    private sealed record RawRow(
        Guid Id,
        long Version,
        IReadOnlyDictionary<string, JsonElement?> Data,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement?>?>? Relations)
    {
        public QueryResultRow ToResultRow() => new(Id, Version, Data, Relations);
    }
}
