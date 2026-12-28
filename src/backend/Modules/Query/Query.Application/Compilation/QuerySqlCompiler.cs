using System.Globalization;
using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Compilation;

/// <summary>
/// Compiles a <see cref="ValidatedQueryPlan"/> into a parameterized Q1/Q2 SQL command.
/// <para>
/// Security invariants:
/// <list type="bullet">
/// <item>The root predicate always starts with application/entity/soft-delete plus the compiled
/// <see cref="RecordScopeAst"/>; authorization is applied before filtering, sorting and paging.</item>
/// <item>All values (guids, department collections, filter values, relation ids, pagination) are
/// bound parameters; only whitelisted identifiers and fixed SQL keywords reach the SQL text.</item>
/// <item>Every field id is re-validated against <c>^[a-z][a-z0-9_]{0,149}$</c> and table aliases
/// are controlled <c>r0</c>, <c>r1</c>, <c>r2</c>... sequence values.</item>
/// <item>Related-entity authorization scopes are written into the <c>LEFT JOIN ... ON</c> clause
/// for project-mode relations and into the <c>EXISTS</c> subquery for to-many relations, so
/// unauthorized related rows can never leak and one-to-many joins never multiply root rows.</item>
/// </list>
/// </para>
/// </summary>
public sealed class QuerySqlCompiler : IQuerySqlCompiler
{
    /// <summary>
    /// Cursor-mode queries fetch <c>page_size + 1</c> rows so the executor can detect
    /// <c>has_more</c>; the executor must trim the extra row before shaping the response.
    /// </summary>
    public const int CursorLookaheadRows = 1;

    private const string TableBusinessRecord = "business.business_record";
    private const string TableRecordRelation = "business.record_relation";
    private const string RelationshipOneToOne = "one_to_one";
    private const string RelationshipOneToMany = "one_to_many";
    private const string RelationshipManyToOne = "many_to_one";
    private const string RelationshipManyToMany = "many_to_many";
    private const string TypeUuid = "uuid";
    private const string TypeReference = "reference";
    private const string TypeInteger = "integer";
    private const string TypeDecimal = "decimal";
    private const string TypeBoolean = "boolean";
    private const string TypeDate = "date";
    private const string TypeDatetime = "datetime";
    private const string TypeMoney = "money";
    private const string TypeQuantity = "quantity";
    private const string CurrencySuffix = "_currency";

    private readonly IRecordScopeSqlCompiler _scopeCompiler;
    private readonly IQueryCursorProtector _cursorProtector;

    public QuerySqlCompiler(IRecordScopeSqlCompiler scopeCompiler, IQueryCursorProtector cursorProtector)
    {
        _scopeCompiler = scopeCompiler ?? throw new ArgumentNullException(nameof(scopeCompiler));
        _cursorProtector = cursorProtector ?? throw new ArgumentNullException(nameof(cursorProtector));
    }

    public CompiledSqlCommand Compile(ValidatedQueryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.IsAggregate)
        {
            throw QueryException.Unprocessable(
                QueryErrorCodes.QuerySchemaInvalid,
                "Aggregate queries must be compiled by the aggregate SQL compiler.");
        }

        ValidatePlanFields(plan);
        ValidatePagination(plan);

        var context = new CompilationContext();
        var selectColumns = new List<string>
        {
            "r0.id AS r0_id",
            "r0.version AS r0_version",
            "r0.data AS r0_data"
        };
        var fromJoins = new List<string>();
        var conditions = new List<string>();

        // Base predicate: application, entity, soft-delete and record-level authorization scope.
        var applicationParameter = context.Add(plan.ApplicationDbId, SqlParameterHints.Uuid);
        var entityParameter = context.Add(plan.EntityDbId, SqlParameterHints.Uuid);
        conditions.Add($"r0.application_id = {applicationParameter}");
        conditions.Add($"r0.entity_id = {entityParameter}");
        conditions.Add("r0.deleted_at IS NULL");
        conditions.Add("(" + CompileScope("r0", plan.RecordScope, plan.Principal, context) + ")");

        if (plan.Filter is not null)
        {
            conditions.Add("(" + CompileFilterNode(plan.Filter, "r0", plan.Fields, context) + ")");
        }

        foreach (var relationship in plan.Relationships)
        {
            if (relationship is null)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Relationship plan entry must not be null.");
            }

            if (string.Equals(relationship.Mode, QueryContractConstants.RelationModeExists, StringComparison.Ordinal))
            {
                conditions.Add(CompileExistsRelationship(
                    relationship,
                    "r0",
                    applicationParameter,
                    plan.Principal,
                    context));
            }
            else if (string.Equals(relationship.Mode, QueryContractConstants.RelationModeProject, StringComparison.Ordinal))
            {
                var projection = CompileProjectRelationship(
                    relationship,
                    "r0",
                    applicationParameter,
                    plan.Principal,
                    context);
                fromJoins.AddRange(projection.Joins);
                selectColumns.AddRange(projection.SelectColumns);
            }
            else
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"Relationship mode '{relationship.Mode}' is not supported; expected 'project' or 'exists'.");
            }
        }

        var effectiveSort = BuildEffectiveSort(plan);
        var orderBy = BuildOrderBy(effectiveSort, plan.Fields);
        var fromClause = BuildFromClause(fromJoins);

        if (string.Equals(plan.PaginationMode, QueryContractConstants.PaginationCursor, StringComparison.Ordinal))
        {
            if (!string.IsNullOrEmpty(plan.Cursor))
            {
                conditions.Add(BuildCursorPredicate(plan, effectiveSort, context));
            }

            var cursorLimitParameter = context.Add(plan.PageSize + CursorLookaheadRows, SqlParameterHints.Integer);
            var cursorSql =
                $"SELECT {string.Join(", ", selectColumns)} FROM {TableBusinessRecord} r0{fromClause}\n" +
                $"WHERE {string.Join(" AND ", conditions)} ORDER BY {orderBy} LIMIT {cursorLimitParameter}";
            return new CompiledSqlCommand(
                cursorSql,
                context.Parameters,
                CountSql: null,
                QueryContractConstants.QueryTimeoutSeconds);
        }

        // Offset pagination: the count query shares the exact same FROM/JOIN/WHERE predicates
        // (authorization scope, root filter and EXISTS predicates) as the main query.
        var limitParameter = context.Add(plan.PageSize, SqlParameterHints.Integer);
        var offset = ((long)plan.Page - 1L) * plan.PageSize;
        var offsetParameter = context.Add(offset, SqlParameterHints.Bigint);
        var whereClause = string.Join(" AND ", conditions);
        var sql =
            $"SELECT {string.Join(", ", selectColumns)} FROM {TableBusinessRecord} r0{fromClause}\n" +
            $"WHERE {whereClause} ORDER BY {orderBy} LIMIT {limitParameter} OFFSET {offsetParameter}";
        var countSql =
            $"SELECT COUNT(*) AS total_count FROM {TableBusinessRecord} r0{fromClause}\nWHERE {whereClause}";
        return new CompiledSqlCommand(
            sql,
            context.Parameters,
            countSql,
            QueryContractConstants.QueryTimeoutSeconds);
    }

    /// <summary>
    /// Returns the deterministic SQL table alias assigned to every relationship node, keyed by
    /// the dot-separated logical alias path (for example <c>customer</c> or <c>items.product</c>).
    /// The value is the alias of the related <c>business.business_record</c> row; project-mode
    /// relations expose columns <c>{alias}_id</c>, <c>{alias}_version</c> and <c>{alias}_data</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> GetRelationshipAliasMap(ValidatedQueryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var nextAlias = 1;
        WalkRelationshipAliases(plan.Relationships, parentPath: null, map, ref nextAlias);
        return map;
    }

    private static void WalkRelationshipAliases(
        IReadOnlyList<QueryRelationshipPlan> relationships,
        string? parentPath,
        Dictionary<string, string> map,
        ref int nextAlias)
    {
        foreach (var relationship in relationships)
        {
            var path = parentPath is null ? relationship.Alias : parentPath + "." + relationship.Alias;
            string alias;
            if (string.Equals(relationship.RelationshipType, RelationshipManyToMany, StringComparison.Ordinal))
            {
                // The junction table consumes one controlled alias before the related record alias.
                nextAlias++;
                alias = "r" + nextAlias.ToString(CultureInfo.InvariantCulture);
                nextAlias++;
            }
            else
            {
                alias = "r" + nextAlias.ToString(CultureInfo.InvariantCulture);
                nextAlias++;
            }

            map[path] = alias;
            WalkRelationshipAliases(relationship.Children, path, map, ref nextAlias);
        }
    }

    private static void ValidatePlanFields(ValidatedQueryPlan plan)
    {
        foreach (var item in plan.Projection)
        {
            if (item is null)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Projection item must not be null.");
            }

            SqlIdentifiers.EnsureFieldId(item.FieldId, "projection");
        }

        foreach (var item in plan.Sort)
        {
            if (item is null)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Sort item must not be null.");
            }

            SqlIdentifiers.EnsureFieldId(item.FieldId, "sort");
            EnsureSortDirection(item.Direction);
        }

        ValidateRelationshipFields(plan.Relationships);
    }

    private static void ValidateRelationshipFields(IReadOnlyList<QueryRelationshipPlan> relationships)
    {
        foreach (var relationship in relationships)
        {
            if (relationship is null)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Relationship plan entry must not be null.");
            }

            foreach (var item in relationship.Projection)
            {
                if (item is null)
                {
                    throw QueryException.BadRequest(
                        QueryErrorCodes.QuerySchemaInvalid,
                        $"Projection item for relationship '{relationship.Alias}' must not be null.");
                }

                SqlIdentifiers.EnsureFieldId(item.FieldId, $"relationship '{relationship.Alias}' projection");
            }

            ValidateRelationshipFields(relationship.Children);
        }
    }

    private static void ValidatePagination(ValidatedQueryPlan plan)
    {
        if (plan.PageSize < 1 || plan.PageSize > QueryContractConstants.MaxPageSize)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryPaginationInvalid,
                $"Pagination page_size must be between 1 and {QueryContractConstants.MaxPageSize}.");
        }

        if (plan.Page < 1)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryPaginationInvalid,
                "Pagination page must be greater than or equal to 1.");
        }
    }

    private string CompileScope(
        string alias,
        RecordScopeAst scope,
        PrincipalContext principal,
        CompilationContext context)
    {
        var fragment = _scopeCompiler.Compile(alias, scope, principal, ref context.ParameterIndex);
        context.Parameters.AddRange(fragment.Parameters);
        return fragment.Sql;
    }

    private ProjectRelationshipCompilation CompileProjectRelationship(
        QueryRelationshipPlan relationship,
        string parentAlias,
        string applicationParameter,
        PrincipalContext principal,
        CompilationContext context)
    {
        EnsureProjectAllowed(relationship);

        var alias = context.AllocateAlias();
        var relatedEntityId = relationship.JoinFromParentAsSource
            ? relationship.TargetEntityDbId
            : relationship.SourceEntityDbId;

        var conditions = new List<string>
        {
            BuildJoinCondition(relationship, parentAlias, alias)
        };
        AppendRelatedRecordPredicates(
            relationship,
            alias,
            relatedEntityId,
            applicationParameter,
            principal,
            conditions,
            context);

        var childJoins = new List<string>();
        var selectColumns = new List<string>
        {
            $"{alias}.id AS {alias}_id",
            $"{alias}.version AS {alias}_version",
            $"{alias}.data AS {alias}_data"
        };

        foreach (var child in relationship.Children)
        {
            if (string.Equals(child.Mode, QueryContractConstants.RelationModeExists, StringComparison.Ordinal))
            {
                // An EXISTS child of a nullable LEFT JOIN is attached to the parent join's ON
                // clause so a missing/filtered relation never drops the root row.
                conditions.Add(CompileExistsRelationship(
                    child,
                    alias,
                    applicationParameter,
                    principal,
                    context));
            }
            else
            {
                var childProjection = CompileProjectRelationship(
                    child,
                    alias,
                    applicationParameter,
                    principal,
                    context);
                childJoins.AddRange(childProjection.Joins);
                selectColumns.AddRange(childProjection.SelectColumns);
            }
        }

        var joins = new List<string>
        {
            $"LEFT JOIN {TableBusinessRecord} {alias} ON {string.Join(" AND ", conditions)}"
        };
        joins.AddRange(childJoins);
        return new ProjectRelationshipCompilation(joins, selectColumns);
    }

    private string CompileExistsRelationship(
        QueryRelationshipPlan relationship,
        string parentAlias,
        string applicationParameter,
        PrincipalContext principal,
        CompilationContext context)
    {
        var relatedEntityId = relationship.JoinFromParentAsSource
            ? relationship.TargetEntityDbId
            : relationship.SourceEntityDbId;

        var relatedAlias = context.AllocateAlias();
        string fromClause;
        var conditions = new List<string>();

        if (string.Equals(relationship.RelationshipType, RelationshipManyToMany, StringComparison.Ordinal))
        {
            // First controlled alias is the junction table, second is the related record.
            var junctionAlias = relatedAlias;
            relatedAlias = context.AllocateAlias();
            var relationshipParameter = context.Add(relationship.RelationshipDbId, SqlParameterHints.Uuid);
            var linkColumn = relationship.JoinFromParentAsSource ? "target_record_id" : "source_record_id";
            var parentColumn = relationship.JoinFromParentAsSource ? "source_record_id" : "target_record_id";
            fromClause =
                $"{TableRecordRelation} {junctionAlias} INNER JOIN {TableBusinessRecord} {relatedAlias} " +
                $"ON {relatedAlias}.id = {junctionAlias}.{linkColumn}";
            conditions.Add($"{junctionAlias}.application_id = {applicationParameter}");
            conditions.Add($"{junctionAlias}.relationship_id = {relationshipParameter}");
            conditions.Add($"{junctionAlias}.{parentColumn} = {parentAlias}.id");
        }
        else
        {
            fromClause = $"{TableBusinessRecord} {relatedAlias}";
            conditions.Add(BuildJoinCondition(relationship, parentAlias, relatedAlias));
        }

        AppendRelatedRecordPredicates(
            relationship,
            relatedAlias,
            relatedEntityId,
            applicationParameter,
            principal,
            conditions,
            context);

        var childJoins = new List<string>();
        foreach (var child in relationship.Children)
        {
            if (string.Equals(child.Mode, QueryContractConstants.RelationModeExists, StringComparison.Ordinal))
            {
                conditions.Add(CompileExistsRelationship(
                    child,
                    relatedAlias,
                    applicationParameter,
                    principal,
                    context));
            }
            else
            {
                var childProjection = CompileProjectRelationship(
                    child,
                    relatedAlias,
                    applicationParameter,
                    principal,
                    context);
                // Project-mode children inside EXISTS only contribute joins and predicates; their
                // columns are not projected from an EXISTS subquery.
                childJoins.AddRange(childProjection.Joins);
            }
        }

        if (childJoins.Count > 0)
        {
            fromClause += "\n" + string.Join("\n", childJoins);
        }

        return $"EXISTS (SELECT 1 FROM {fromClause} WHERE {string.Join(" AND ", conditions)})";
    }

    private void AppendRelatedRecordPredicates(
        QueryRelationshipPlan relationship,
        string alias,
        Guid relatedEntityId,
        string applicationParameter,
        PrincipalContext principal,
        List<string> conditions,
        CompilationContext context)
    {
        var entityParameter = context.Add(relatedEntityId, SqlParameterHints.Uuid);
        conditions.Add($"{alias}.application_id = {applicationParameter}");
        conditions.Add($"{alias}.entity_id = {entityParameter}");
        conditions.Add($"{alias}.deleted_at IS NULL");
        // Target record scope is compiled inline in the join/subquery predicate so unauthorized
        // related rows are excluded before any projection or filter is applied.
        conditions.Add("(" + CompileScope(alias, relationship.AuthorizedScope, principal, context) + ")");
        if (relationship.Filter is not null)
        {
            conditions.Add("(" + CompileFilterNode(relationship.Filter, alias, relationship.TargetFields, context) + ")");
        }
    }

    private static void EnsureProjectAllowed(QueryRelationshipPlan relationship)
    {
        if (string.Equals(relationship.RelationshipType, RelationshipManyToMany, StringComparison.Ordinal)
            || IsToManyRelationship(relationship.RelationshipType, relationship.JoinFromParentAsSource))
        {
            throw QueryException.Unprocessable(
                QueryErrorCodes.QueryFanoutRisk,
                $"Relationship '{relationship.RelationshipCode}' is to-many from the queried entity and must use mode 'exists' to prevent row fan-out.");
        }
    }

    private static bool IsToManyRelationship(string relationshipType, bool parentIsSource) => relationshipType switch
    {
        RelationshipOneToOne => false,
        RelationshipManyToOne => !parentIsSource,
        RelationshipOneToMany => parentIsSource,
        RelationshipManyToMany => true,
        _ => true
    };

    private static string BuildJoinCondition(
        QueryRelationshipPlan relationship,
        string parentAlias,
        string relatedAlias)
    {
        if (string.Equals(relationship.RelationshipType, RelationshipManyToMany, StringComparison.Ordinal))
        {
            throw QueryException.Unprocessable(
                QueryErrorCodes.QueryFanoutRisk,
                "Many-to-many relationships cannot be joined in project mode.");
        }

        var targetFieldId = SqlIdentifiers.EnsureFieldId(
            relationship.TargetFieldId,
            $"relationship '{relationship.RelationshipCode}' target_field_id");
        if (relationship.JoinFromParentAsSource)
        {
            // The target entity holds the reference field pointing at the parent (source) id.
            return $"({relatedAlias}.data ->> '{targetFieldId}')::uuid = {parentAlias}.id";
        }

        // The parent (target) entity holds the reference field pointing at the related (source) id.
        return $"{relatedAlias}.id = ({parentAlias}.data ->> '{targetFieldId}')::uuid";
    }

    private string CompileFilterNode(
        FilterNode node,
        string alias,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields,
        CompilationContext context)
    {
        var resolver = new QueryFilterFieldResolver(alias, fields);
        var sink = new QueryFilterParameterSink(context);
        return FilterSqlCompiler.Compile(node, resolver, sink);
    }

    private sealed class QueryFilterFieldResolver : IFilterSqlFieldResolver
    {
        private readonly string _alias;
        private readonly IReadOnlyDictionary<string, QueryFieldMetadata> _fields;

        public QueryFilterFieldResolver(string alias, IReadOnlyDictionary<string, QueryFieldMetadata> fields)
        {
            _alias = alias;
            _fields = fields;
        }

        public FilterSqlFieldBinding Resolve(string fieldId)
        {
            var field = ResolveField(_alias, fieldId, _fields);
            var isMoney = field.ValueKind == FieldValueKind.Numeric
                && string.Equals(field.ValuePropertyName, "amount", StringComparison.Ordinal);
            string? moneyAmount = null;
            string? moneyCurrency = null;
            if (isMoney)
            {
                var safeFieldId = SqlIdentifiers.EnsureFieldId(fieldId, "money filter");
                moneyAmount = field.ComparableExpression;
                moneyCurrency = $"({_alias}.data -> '{safeFieldId}' ->> 'currency')";
            }

            return new FilterSqlFieldBinding(
                FieldId: fieldId,
                Expression: field.ComparableExpression,
                TextExpression: field.TextExpression,
                IsMoney: isMoney,
                MoneyAmountExpression: moneyAmount,
                MoneyCurrencyExpression: moneyCurrency,
                ScalarParameterHint: field.ParameterHint,
                ConvertScalar: (value, id) => ConvertValue(field, id, value));
        }
    }

    private sealed class QueryFilterParameterSink : IFilterSqlParameterSink
    {
        private readonly CompilationContext _context;

        public QueryFilterParameterSink(CompilationContext context)
        {
            _context = context;
        }

        public string Add(object value, string? dbTypeHint) =>
            _context.Add(value, dbTypeHint ?? SqlParameterHints.Text);
    }

    private static object ConvertValue(FieldSql field, string fieldId, JsonElement value)
    {
        if (field.ValuePropertyName is not null && value.ValueKind == JsonValueKind.Object)
        {
            if (!value.TryGetProperty(field.ValuePropertyName, out var inner))
            {
                throw TypeMismatch(fieldId, field.ValueKind == FieldValueKind.Numeric ? "numeric" : "value");
            }

            value = inner;
        }

        switch (field.ValueKind)
        {
            case FieldValueKind.Text:
                if (value.ValueKind != JsonValueKind.String)
                {
                    throw TypeMismatch(fieldId, "string");
                }

                return value.GetString()!;

            case FieldValueKind.Uuid:
                if (value.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(value.GetString(), out var guid))
                {
                    throw TypeMismatch(fieldId, "uuid");
                }

                return guid;

            case FieldValueKind.Integer:
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
                {
                    return number;
                }

                if (value.ValueKind == JsonValueKind.String
                    && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInteger))
                {
                    return parsedInteger;
                }

                throw TypeMismatch(fieldId, "integer");

            case FieldValueKind.Numeric:
                if (value.ValueKind == JsonValueKind.Number
                    && (value.TryGetDecimal(out var numberDecimal)
                        || decimal.TryParse(value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture, out numberDecimal)))
                {
                    return numberDecimal;
                }

                if (value.ValueKind == JsonValueKind.String
                    && decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDecimal))
                {
                    return parsedDecimal;
                }

                throw TypeMismatch(fieldId, "numeric");

            case FieldValueKind.Boolean:
                if (value.ValueKind == JsonValueKind.True)
                {
                    return true;
                }

                if (value.ValueKind == JsonValueKind.False)
                {
                    return false;
                }

                if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsedBoolean))
                {
                    return parsedBoolean;
                }

                throw TypeMismatch(fieldId, "boolean");

            case FieldValueKind.Timestamp:
                if (value.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(
                        value.GetString(),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var timestamp))
                {
                    return timestamp;
                }

                throw TypeMismatch(fieldId, "datetime");

            default:
                throw TypeMismatch(fieldId, "value");
        }
    }

    private static object ConvertCursorValue(FieldSql field, string raw)
    {
        switch (field.ValueKind)
        {
            case FieldValueKind.Text:
                return raw;

            case FieldValueKind.Uuid:
                if (!Guid.TryParse(raw, out var guid))
                {
                    throw InvalidCursorValue();
                }

                return guid;

            case FieldValueKind.Integer:
                if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
                {
                    throw InvalidCursorValue();
                }

                return integer;

            case FieldValueKind.Numeric:
                if (!decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    throw InvalidCursorValue();
                }

                return number;

            case FieldValueKind.Boolean:
                if (!bool.TryParse(raw, out var boolean))
                {
                    throw InvalidCursorValue();
                }

                return boolean;

            case FieldValueKind.Timestamp:
                if (!DateTimeOffset.TryParse(
                        raw,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var timestamp))
                {
                    throw InvalidCursorValue();
                }

                return timestamp;

            default:
                throw InvalidCursorValue();
        }
    }

    private static FieldSql ResolveField(
        string alias,
        string fieldId,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields)
    {
        SqlIdentifiers.EnsureFieldId(fieldId, "filter/sort");
        if (!fields.TryGetValue(fieldId, out var metadata))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryFieldUnknown,
                $"Field '{fieldId}' is not defined for the queried entity.");
        }

        if (metadata.IsSystemField)
        {
            var column = $"{alias}.{fieldId}";
            return metadata.LogicalType switch
            {
                TypeUuid => new FieldSql(column, column, $"{column}::text", SqlParameterHints.Uuid, FieldValueKind.Uuid),
                TypeDatetime => new FieldSql(column, column, null, SqlParameterHints.Timestamptz, FieldValueKind.Timestamp),
                TypeInteger => new FieldSql(column, column, $"{column}::text", SqlParameterHints.Bigint, FieldValueKind.Integer),
                _ => new FieldSql(column, column, column, SqlParameterHints.Text, FieldValueKind.Text)
            };
        }

        // Synthetic currency dimension (<money_field_id>_currency) maps to the money object's
        // currency member instead of a stored business field.
        if (string.Equals(metadata.LogicalType, "string", StringComparison.Ordinal)
            && fieldId.EndsWith(CurrencySuffix, StringComparison.Ordinal))
        {
            var baseFieldId = fieldId[..^CurrencySuffix.Length];
            if (baseFieldId.Length > 0
                && fields.TryGetValue(baseFieldId, out var baseMetadata)
                && !baseMetadata.IsSystemField
                && string.Equals(baseMetadata.LogicalType, TypeMoney, StringComparison.Ordinal))
            {
                SqlIdentifiers.EnsureFieldId(baseFieldId, "money currency dimension");
                var currencyExpression = $"({alias}.data -> '{baseFieldId}' ->> 'currency')";
                return new FieldSql(
                    currencyExpression,
                    currencyExpression,
                    currencyExpression,
                    SqlParameterHints.Text,
                    FieldValueKind.Text);
            }
        }

        switch (metadata.LogicalType)
        {
            case TypeMoney:
            {
                var amountText = $"({alias}.data -> '{fieldId}' ->> 'amount')";
                return new FieldSql(
                    amountText + "::numeric",
                    amountText,
                    null,
                    SqlParameterHints.Numeric,
                    FieldValueKind.Numeric,
                    ValuePropertyName: "amount");
            }

            case TypeQuantity:
            {
                var valueText = $"({alias}.data -> '{fieldId}' ->> 'value')";
                return new FieldSql(
                    valueText + "::numeric",
                    valueText,
                    null,
                    SqlParameterHints.Numeric,
                    FieldValueKind.Numeric,
                    ValuePropertyName: "value");
            }

            case TypeInteger:
            case TypeDecimal:
            {
                var raw = $"({alias}.data ->> '{fieldId}')";
                return new FieldSql(
                    raw + "::numeric",
                    raw,
                    null,
                    SqlParameterHints.Numeric,
                    FieldValueKind.Numeric);
            }

            case TypeBoolean:
            {
                var raw = $"({alias}.data ->> '{fieldId}')";
                return new FieldSql(
                    raw + "::boolean",
                    raw,
                    null,
                    SqlParameterHints.Boolean,
                    FieldValueKind.Boolean);
            }

            case TypeDatetime:
            {
                var raw = $"({alias}.data ->> '{fieldId}')";
                return new FieldSql(
                    raw + "::timestamptz",
                    raw,
                    null,
                    SqlParameterHints.Timestamptz,
                    FieldValueKind.Timestamp);
            }

            case TypeDate:
            {
                var raw = $"({alias}.data ->> '{fieldId}')";
                return new FieldSql(raw, raw, raw, SqlParameterHints.Text, FieldValueKind.Text);
            }

            case TypeUuid:
            case TypeReference:
            {
                var raw = $"({alias}.data ->> '{fieldId}')";
                return new FieldSql(
                    raw + "::uuid",
                    raw,
                    raw,
                    SqlParameterHints.Uuid,
                    FieldValueKind.Uuid);
            }

            default:
            {
                var raw = $"({alias}.data ->> '{fieldId}')";
                return new FieldSql(raw, raw, raw, SqlParameterHints.Text, FieldValueKind.Text);
            }
        }
    }

    private static IReadOnlyList<SortSpec> BuildEffectiveSort(ValidatedQueryPlan plan)
    {
        var sort = new List<SortSpec>();
        foreach (var item in plan.Sort)
        {
            if (item is null)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Sort item must not be null.");
            }

            SqlIdentifiers.EnsureFieldId(item.FieldId, "sort");
            EnsureSortDirection(item.Direction);
            sort.Add(item);
        }

        if (sort.Count == 0)
        {
            sort.Add(new SortSpec("modified_at", "desc"));
        }

        if (!sort.Any(item => string.Equals(item.FieldId, "id", StringComparison.Ordinal)))
        {
            // Deterministic tie-breaker for stable offset and cursor pagination.
            sort.Add(new SortSpec("id", "asc"));
        }

        return sort;
    }

    private static void EnsureSortDirection(string? direction)
    {
        if (direction is not ("asc" or "desc"))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySortInvalid,
                $"Sort direction '{direction}' is not supported; expected 'asc' or 'desc'.");
        }
    }

    private static string BuildOrderBy(
        IReadOnlyList<SortSpec> sort,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields)
    {
        var parts = new List<string>(sort.Count);
        foreach (var item in sort)
        {
            var field = ResolveField("r0", item.FieldId, fields);
            var direction = string.Equals(item.Direction, "desc", StringComparison.Ordinal) ? "DESC" : "ASC";
            parts.Add($"{field.ComparableExpression} {direction} NULLS LAST");
        }

        return string.Join(", ", parts);
    }

    private string BuildCursorPredicate(
        ValidatedQueryPlan plan,
        IReadOnlyList<SortSpec> sort,
        CompilationContext context)
    {
        var payload = _cursorProtector.Decode(plan.Cursor!);
        var expectedBinding = QueryCursorBinding.Compute(plan);
        if (!string.Equals(payload.Binding, expectedBinding, StringComparison.Ordinal))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryPaginationInvalid,
                "Pagination cursor does not match the current query context.");
        }

        var expectedKeys = new List<string>(sort.Count);
        foreach (var item in sort)
        {
            expectedKeys.Add(item.FieldId + ":" + item.Direction);
        }

        if (payload.SortKeys.Count != expectedKeys.Count
            || !payload.SortKeys.SequenceEqual(expectedKeys, StringComparer.Ordinal))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryPaginationInvalid,
                "Pagination cursor does not match the current sort specification.");
        }

        var fields = new List<FieldSql>(sort.Count);
        var parameterNames = new List<string?>(sort.Count);
        for (var index = 0; index < sort.Count; index++)
        {
            var item = sort[index];
            var field = ResolveField("r0", item.FieldId, plan.Fields);
            fields.Add(field);

            var raw = payload.Values[index];
            if (raw is null)
            {
                parameterNames.Add(null);
                continue;
            }

            var converted = ConvertCursorValue(field, raw);
            parameterNames.Add(context.Add(converted, field.ParameterHint));
        }

        // Lexicographic keyset predicate:
        //   (c0 after v0) OR (c0 = v0 AND c1 after v1) OR (c0 = v0 AND c1 = v1 AND id after vid)
        // ORDER BY uses NULLS LAST on every column, so for a non-null cursor value rows with a
        // NULL value in that column come after it; a NULL cursor value has no strictly-after rows.
        var branches = new List<string>(sort.Count);
        var prefixParts = new List<string>(sort.Count);
        for (var index = 0; index < sort.Count; index++)
        {
            var field = fields[index];
            var raw = payload.Values[index];
            var parameter = parameterNames[index];
            string equality;
            string branch;
            if (raw is null)
            {
                equality = $"({field.ComparableExpression} IS NULL)";
                branch = "FALSE";
            }
            else
            {
                equality = $"({field.ComparableExpression} = {parameter})";
                var comparison = string.Equals(sort[index].Direction, "desc", StringComparison.Ordinal) ? "<" : ">";
                branch = $"({field.ComparableExpression} {comparison} {parameter} OR {field.ComparableExpression} IS NULL)";
            }

            var branchTerms = new List<string>(prefixParts.Count + 1);
            branchTerms.AddRange(prefixParts);
            branchTerms.Add(branch);
            branches.Add("(" + string.Join(" AND ", branchTerms) + ")");
            prefixParts.Add(equality);
        }

        return "(" + string.Join(" OR ", branches) + ")";
    }

    private static string BuildFromClause(IReadOnlyList<string> joins) =>
        joins.Count == 0 ? string.Empty : "\n" + string.Join("\n", joins);

    private static QueryException TypeMismatch(string fieldId, string expected) =>
        QueryException.BadRequest(
            QueryErrorCodes.QueryValueTypeMismatch,
            $"Filter value for field '{fieldId}' is not a valid {expected} value.");

    private static QueryException InvalidCursorValue() =>
        QueryException.BadRequest(
            QueryErrorCodes.QueryPaginationInvalid,
            "Pagination cursor contains a value that does not match the sort field type.");

    private sealed record ProjectRelationshipCompilation(
        IReadOnlyList<string> Joins,
        IReadOnlyList<string> SelectColumns);

    private sealed record FieldSql(
        string ComparableExpression,
        string NullExpression,
        string? TextExpression,
        string ParameterHint,
        FieldValueKind ValueKind,
        string? ValuePropertyName = null);

    private enum FieldValueKind
    {
        Text,
        Uuid,
        Integer,
        Numeric,
        Boolean,
        Timestamp
    }

    private sealed class CompilationContext
    {
        private int _nextTableAlias = 1;

        public int ParameterIndex;

        public List<CompiledSqlParameter> Parameters { get; } = [];

        public string AllocateAlias()
        {
            var alias = "r" + _nextTableAlias.ToString(CultureInfo.InvariantCulture);
            _nextTableAlias++;
            return alias;
        }

        public string Add(object? value, string dbTypeHint)
        {
            var name = "p" + ParameterIndex.ToString(CultureInfo.InvariantCulture);
            Parameters.Add(new CompiledSqlParameter(name, value, dbTypeHint));
            ParameterIndex++;
            return "@" + name;
        }
    }
}
