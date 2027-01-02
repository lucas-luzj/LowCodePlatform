using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Services;

/// <summary>
/// Orchestrates the BQM execution pipeline: JSON Schema validation, request deserialization,
/// semantic validation and authorization planning, SQL compilation, execution and finally
/// deterministic result field trimming/masking for the root entity and every projected relation.
/// </summary>
public sealed class QueryRuntime : IQueryRuntime
{
    private const string SystemFieldId = "id";
    private const string SystemFieldVersion = "version";

    private static readonly JsonSerializerOptions RequestJsonOptions = new(JsonSerializerDefaults.General);

    private readonly IBqmSchemaValidator _schemaValidator;
    private readonly IQueryValidator _validator;
    private readonly IQuerySqlCompiler _sqlCompiler;
    private readonly IAggregateSqlCompiler _aggregateSqlCompiler;
    private readonly IQueryExecutor _executor;
    private readonly IFieldMasker _fieldMasker;
    private readonly ComputedFieldDisplayProjector? _computedFieldDisplayProjector;
    private readonly IFieldAccessEvaluator? _fieldAccessEvaluator;

    public QueryRuntime(
        IBqmSchemaValidator schemaValidator,
        IQueryValidator validator,
        IQuerySqlCompiler sqlCompiler,
        IAggregateSqlCompiler aggregateSqlCompiler,
        IQueryExecutor executor,
        IFieldMasker fieldMasker,
        ComputedFieldDisplayProjector? computedFieldDisplayProjector = null,
        IFieldAccessEvaluator? fieldAccessEvaluator = null)
    {
        _schemaValidator = schemaValidator ?? throw new ArgumentNullException(nameof(schemaValidator));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _sqlCompiler = sqlCompiler ?? throw new ArgumentNullException(nameof(sqlCompiler));
        _aggregateSqlCompiler = aggregateSqlCompiler ?? throw new ArgumentNullException(nameof(aggregateSqlCompiler));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _fieldMasker = fieldMasker ?? throw new ArgumentNullException(nameof(fieldMasker));
        _computedFieldDisplayProjector = computedFieldDisplayProjector;
        _fieldAccessEvaluator = fieldAccessEvaluator;
    }

    public async Task<QueryResultPage> QueryAsync(
        string applicationCode,
        JsonElement rawRequest,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentNullException.ThrowIfNull(principal);

        var request = ParseAndValidate(rawRequest);
        if (IsAggregateRequest(request))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryAggregateInvalid,
                "Aggregate queries must be sent to the aggregate query endpoint.");
        }

        var plan = await _validator
            .ValidateAndAuthorizeAsync(applicationCode, request, principal, cancellationToken)
            .ConfigureAwait(false);
        if (plan.IsAggregate)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryAggregateInvalid,
                "Aggregate queries must be sent to the aggregate query endpoint.");
        }

        var hasDerivedProjection = plan.Projection.Any(item =>
            plan.Fields.TryGetValue(item.FieldId, out var metadata) && metadata.IsDerived);
        ComputedFieldDisplayProjector.ComputedFieldDisplayPlan? computedProjection = null;
        if (hasDerivedProjection)
        {
            if (_computedFieldDisplayProjector is null)
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryDerivedFieldUnsupported,
                    "The computed display projection service is not available.");
            }

            computedProjection = await _computedFieldDisplayProjector
                .PrepareAsync(plan, cancellationToken).ConfigureAwait(false);
            if (computedProjection is null)
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryComputedFieldSnapshotUnavailable,
                    "The exact published computed-field snapshot is unavailable.");
            }

            plan = plan with { RecordScope = computedProjection.RecordScope };
        }

        var command = _sqlCompiler.Compile(plan);
        if (computedProjection is not null)
        {
            await _computedFieldDisplayProjector!.EnsurePolicyRevisionCurrentAsync(
                computedProjection,
                cancellationToken).ConfigureAwait(false);
        }

        var page = await _executor.ExecuteListAsync(command, plan, cancellationToken).ConfigureAwait(false);
        return ApplyListFieldSecurity(page, plan, computedProjection);
    }

    public async Task<AggregateQueryResult> AggregateAsync(
        string applicationCode,
        JsonElement rawRequest,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentNullException.ThrowIfNull(principal);

        var request = ParseAndValidate(rawRequest);
        if (!IsAggregateRequest(request))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryAggregateInvalid,
                "The aggregate endpoint requires at least one group_by field or aggregate entry.");
        }

        var plan = await _validator
            .ValidateAndAuthorizeAsync(applicationCode, request, principal, cancellationToken)
            .ConfigureAwait(false);
        if (!plan.IsAggregate)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryAggregateInvalid,
                "The aggregate endpoint requires at least one group_by field or aggregate entry.");
        }

        var command = _aggregateSqlCompiler.Compile(plan);
        return await _executor.ExecuteAggregateAsync(command, plan, cancellationToken).ConfigureAwait(false);
    }

    private QueryRequest ParseAndValidate(JsonElement rawRequest)
    {
        if (rawRequest.ValueKind == JsonValueKind.Undefined)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "The query request body is required.");
        }

        var diagnostics = _schemaValidator.Validate(rawRequest);
        if (diagnostics.Count > 0)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "The query request failed JSON Schema validation.",
                diagnostics);
        }

        QueryRequest? request;
        try
        {
            request = rawRequest.Deserialize<QueryRequest>(RequestJsonOptions);
        }
        catch (JsonException)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "The query request could not be deserialized.",
                diagnostics: null);
        }

        if (request is null || request.Source is null || string.IsNullOrWhiteSpace(request.Source.EntityId))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Query 'source.entity_id' is required.");
        }

        return request;
    }

    private static bool IsAggregateRequest(QueryRequest request) =>
        (request.Aggregates is { Count: > 0 }) || (request.GroupBy is { Count: > 0 });

    private QueryResultPage ApplyListFieldSecurity(
        QueryResultPage page,
        ValidatedQueryPlan plan,
        ComputedFieldDisplayProjector.ComputedFieldDisplayPlan? computedProjection)
    {
        ArgumentNullException.ThrowIfNull(page);
        var relationshipPlans = CollectProjectRelationshipPlans(plan);

        var items = new List<QueryResultRow>(page.Items.Count);
        foreach (var row in page.Items)
        {
            if (row is null)
            {
                continue;
            }

            var computedValues = computedProjection is null
                ? null
                : ComputedFieldDisplayProjector.EvaluateRow(row, computedProjection);
            var data = ShapeFields(
                row.Data,
                plan.Projection,
                plan.Fields,
                plan.FieldPolicies,
                row.Id,
                row.Version,
                computedValues);

            IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement?>?>? relations = null;
            if (row.Relations is not null)
            {
                var shapedRelations = new Dictionary<string, IReadOnlyDictionary<string, JsonElement?>?>(StringComparer.Ordinal);
                foreach (var (path, relationData) in row.Relations)
                {
                    if (!relationshipPlans.TryGetValue(path, out var relationshipPlan))
                    {
                        // Unknown relation keys never leave the runtime.
                        continue;
                    }

                    if (relationData is null)
                    {
                        shapedRelations[path] = null;
                        continue;
                    }

                    shapedRelations[path] = ShapeFields(
                        relationData,
                        relationshipPlan.Projection,
                        relationshipPlan.TargetFields,
                        relationshipPlan.FieldPolicies,
                        rowId: null,
                        rowVersion: null);
                }

                relations = shapedRelations;
            }

            items.Add(new QueryResultRow(row.Id, row.Version, data, relations));
        }

        return page with
        {
            Items = items,
            FieldPermissions = ProjectFieldPermissions(plan)
        };
    }

    private IReadOnlyDictionary<string, QueryFieldPermissionProjection> ProjectFieldPermissions(
        ValidatedQueryPlan plan)
    {
        var result = new Dictionary<string, QueryFieldPermissionProjection>(StringComparer.Ordinal);
        foreach (var fieldId in plan.Fields.Keys.OrderBy(value => value, StringComparer.Ordinal))
        {
            // The state enum is the A3-authoritative field permission vocabulary approved
            // by R2-DEC-13. A missing A3 evaluator produces an empty projection, never visible.
            var state = _fieldAccessEvaluator is null
                ? QueryFieldPermissionStates.Hidden
                : plan.FieldPolicies.TryGetValue(fieldId, out var policy)
                    ? policy.Level switch
                    {
                        FieldPermissionLevel.Edit => QueryFieldPermissionStates.Visible,
                        FieldPermissionLevel.Masked => QueryFieldPermissionStates.Masked,
                        FieldPermissionLevel.Read => QueryFieldPermissionStates.ReadOnly,
                        FieldPermissionLevel.WriteOnly => QueryFieldPermissionStates.WriteOnly,
                        FieldPermissionLevel.Hidden => QueryFieldPermissionStates.Hidden,
                        _ => QueryFieldPermissionStates.Hidden
                    }
                    : QueryFieldPermissionStates.Visible;

            var canFilter = _fieldAccessEvaluator?.IsFieldAllowed(plan.FieldPolicies, fieldId, FieldAccessPurpose.Filter) ?? false;
            var canSort = _fieldAccessEvaluator?.IsFieldAllowed(plan.FieldPolicies, fieldId, FieldAccessPurpose.Sort) ?? false;
            var canAggregate = _fieldAccessEvaluator?.IsFieldAllowed(plan.FieldPolicies, fieldId, FieldAccessPurpose.Aggregate) ?? false;
            var canExport = _fieldAccessEvaluator?.IsFieldAllowed(plan.FieldPolicies, fieldId, FieldAccessPurpose.Export) ?? false;
            var canCompute = _fieldAccessEvaluator?.IsFieldAllowed(plan.FieldPolicies, fieldId, FieldAccessPurpose.Compute) ?? false;

            result[fieldId] = new QueryFieldPermissionProjection(
                state,
                canFilter,
                canSort,
                canAggregate,
                canExport,
                canCompute);
        }

        return result;
    }

    private static Dictionary<string, QueryRelationshipPlan> CollectProjectRelationshipPlans(ValidatedQueryPlan plan)
    {
        var result = new Dictionary<string, QueryRelationshipPlan>(StringComparer.Ordinal);
        Walk(plan.Relationships, parentPath: null, result);
        return result;
    }

    private static void Walk(
        IReadOnlyList<QueryRelationshipPlan> relationships,
        string? parentPath,
        Dictionary<string, QueryRelationshipPlan> result)
    {
        foreach (var relationship in relationships)
        {
            if (relationship is null)
            {
                continue;
            }

            var path = parentPath is null ? relationship.Alias : parentPath + "." + relationship.Alias;
            if (!string.Equals(relationship.Mode, QueryContractConstants.RelationModeProject, StringComparison.Ordinal))
            {
                continue;
            }

            result[path] = relationship;
            Walk(relationship.Children, path, result);
        }
    }

    private IReadOnlyDictionary<string, JsonElement?> ShapeFields(
        IReadOnlyDictionary<string, JsonElement?> rawData,
        IReadOnlyList<QueryProjectionItem> projection,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields,
        IReadOnlyDictionary<string, FieldPolicyRule> policies,
        Guid? rowId,
        long? rowVersion,
        IReadOnlyDictionary<string, JsonElement?>? computedValues = null)
    {
        var result = new Dictionary<string, JsonElement?>(StringComparer.Ordinal);

        if (projection.Count > 0)
        {
            foreach (var item in projection)
            {
                if (item is null)
                {
                    continue;
                }

                var policy = ResolvePolicy(policies, item.FieldId);
                if (!IsFieldReadAllowed(policy))
                {
                    continue;
                }

                if (fields.TryGetValue(item.FieldId, out var metadata) && metadata.IsDerived)
                {
                    if (computedValues is not null
                        && computedValues.TryGetValue(item.FieldId, out var computedValue))
                    {
                        result[item.Alias ?? item.FieldId] = computedValue;
                    }

                    continue;
                }

                var key = item.Alias ?? item.FieldId;
                if (fields.TryGetValue(item.FieldId, out var systemMetadata) && systemMetadata.IsSystemField)
                {
                    result[key] = ApplyMask(ResolveSystemField(item.FieldId, rawData, rowId, rowVersion), policy);
                    continue;
                }

                JsonElement? value = rawData.TryGetValue(item.FieldId, out var existing) ? existing : null;
                result[key] = ApplyMask(value, policy);
            }

            return result;
        }

        foreach (var (fieldId, value) in rawData)
        {
            if (fields.TryGetValue(fieldId, out var metadata) && metadata.IsDerived)
            {
                continue;
            }

            var policy = ResolvePolicy(policies, fieldId);
            if (!IsFieldReadAllowed(policy))
            {
                continue;
            }

            result[fieldId] = ApplyMask(value, policy);
        }

        return result;
    }

    private static FieldPolicyRule? ResolvePolicy(
        IReadOnlyDictionary<string, FieldPolicyRule> policies,
        string fieldId)
    {
        if (policies.TryGetValue(fieldId, out var rule))
        {
            return rule;
        }

        foreach (var (key, candidate) in policies)
        {
            if (string.Equals(key, fieldId, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool IsUnreadable(FieldPermissionLevel level) =>
        level is FieldPermissionLevel.Hidden or FieldPermissionLevel.WriteOnly;

    /// <summary>
    /// Unified read guard for field shaping: Hidden/WriteOnly is never readable, and a usage
    /// whitelist that omits <c>read</c> also forbids returning the field (including implicit
    /// projections that do not go through <c>QueryValidator.ValidateProjection</c>).
    /// </summary>
    private static bool IsFieldReadAllowed(FieldPolicyRule? policy)
    {
        if (policy is null)
        {
            return true;
        }

        if (IsUnreadable(policy.Level))
        {
            return false;
        }

        return policy.Usages is null
            || policy.Usages.Contains(AuthorizationContractConstants.FieldUsageRead, StringComparer.Ordinal);
    }

    private static JsonElement? ResolveSystemField(
        string fieldId,
        IReadOnlyDictionary<string, JsonElement?> rawData,
        Guid? rowId,
        long? rowVersion)
    {
        if (string.Equals(fieldId, SystemFieldId, StringComparison.Ordinal) && rowId is { } id)
        {
            return JsonSerializer.SerializeToElement(id.ToString("D"));
        }

        if (string.Equals(fieldId, SystemFieldVersion, StringComparison.Ordinal) && rowVersion is { } version)
        {
            return JsonSerializer.SerializeToElement(version);
        }

        return rawData.TryGetValue(fieldId, out var existing) ? existing : null;
    }

    private JsonElement? ApplyMask(JsonElement? value, FieldPolicyRule? policy)
    {
        if (policy is null
            || policy.Level != FieldPermissionLevel.Masked
            || value is null
            || value.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return value;
        }

        var element = value.Value;
        var raw = element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? string.Empty
            : element.GetRawText();
        var masked = _fieldMasker.Mask(raw, policy.MaskStrategy);
        return JsonSerializer.SerializeToElement(masked).Clone();
    }
}
