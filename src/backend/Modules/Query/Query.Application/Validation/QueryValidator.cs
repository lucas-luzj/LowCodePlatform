using System.Text.Json;
using System.Text.RegularExpressions;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Application.Compilation;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.Domain.Filtering;

namespace LowCodePlatform.Query.Application.Validation;

/// <summary>
/// Semantic validator and authorization planner for BQM requests. Resolves published
/// entity/relationship definitions, evaluates <see cref="IAuthorizationPdp"/> for the
/// root entity and every related entity, validates fields/permissions/relationships/
/// aggregates/pagination budgets and produces a <see cref="ValidatedQueryPlan"/>.
/// </summary>
public sealed class QueryValidator : IQueryValidator
{
    private const string ActionRead = "read";
    private const string TypeInteger = "integer";
    private const string TypeDecimal = "decimal";
    private const string TypeQuantity = "quantity";
    private const string RelationshipOneToOne = "one_to_one";
    private const string RelationshipOneToMany = "one_to_many";
    private const string RelationshipManyToOne = "many_to_one";
    private const string RelationshipManyToMany = "many_to_many";
    private const int CursorMaxLength = HmacQueryCursorProtector.MaxCursorLength;

    private static readonly Regex IdentifierPattern =
        new(@"^[a-z][a-z0-9_]{0,149}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AliasPattern =
        new(@"^[a-z][a-z0-9_]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> NumericAggregateTypes =
        new(StringComparer.Ordinal) { TypeInteger, TypeDecimal, QueryFieldCatalog.MoneyLogicalType, TypeQuantity };

    private readonly IRecordIdentityResolver _identityResolver;
    private readonly IAuthorizationPdp _pdp;
    private readonly IApplicationAccessEvaluator _applicationAccessEvaluator;
    private readonly IApplicationRepository _applications;
    private readonly IAuthorizationPolicyStore? _policyStore;
    private readonly FilterAstParser _filterParser = new();

    public QueryValidator(
        IRecordIdentityResolver identityResolver,
        IAuthorizationPdp pdp,
        IApplicationAccessEvaluator applicationAccessEvaluator,
        IApplicationRepository applications,
        IAuthorizationPolicyStore? policyStore = null)
    {
        _identityResolver = identityResolver ?? throw new ArgumentNullException(nameof(identityResolver));
        _pdp = pdp ?? throw new ArgumentNullException(nameof(pdp));
        _applicationAccessEvaluator = applicationAccessEvaluator
            ?? throw new ArgumentNullException(nameof(applicationAccessEvaluator));
        _applications = applications ?? throw new ArgumentNullException(nameof(applications));
        _policyStore = policyStore;
    }

    public async Task<ValidatedQueryPlan> ValidateAndAuthorizeAsync(
        string applicationCode,
        QueryRequest request,
        PrincipalContext principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(principal);

        if (request.Source is null || string.IsNullOrWhiteSpace(request.Source.EntityId))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                "Query 'source.entity_id' is required.");
        }

        EnsureIdentifier(request.Source.EntityId, "source.entity_id");

        // Resolve and authorize the application before entity lookup so callers
        // without application access cannot probe entity existence or archived state.
        var application = await _applications.GetByCodeAsync(applicationCode, cancellationToken).ConfigureAwait(false);
        if (application is null || !string.Equals(application.Status, "active", StringComparison.Ordinal))
        {
            throw QueryException.NotFound(
                QueryErrorCodes.QueryEntityNotFound,
                $"Application '{applicationCode}' was not found.");
        }

        var policyRevisionBefore = await ReadPolicyRevisionAsync(application.Id, cancellationToken).ConfigureAwait(false);
        var applicationDecision = await _applicationAccessEvaluator.EvaluateAsync(
            principal,
            application.Id,
            application.ApplicationCode,
            cancellationToken).ConfigureAwait(false);
        if (!applicationDecision.Allowed)
        {
            var unavailable = string.Equals(
                applicationDecision.ReasonCode,
                AuthorizationErrorCodes.ServiceUnavailable,
                StringComparison.Ordinal);
            throw new QueryException(
                unavailable ? AuthorizationErrorCodes.ServiceUnavailable : AuthorizationErrorCodes.ApplicationAccessDenied,
                unavailable
                    ? "Authorization service is temporarily unavailable."
                    : "The principal is not authorized to access this application.",
                unavailable ? 503 : 403);
        }

        var cache = new ResolutionCache();
        var entity = await ResolveEntityAsync(applicationCode, request.Source.EntityId, cache, cancellationToken)
            .ConfigureAwait(false);

        var aggregates = request.Aggregates ?? [];
        var groupBy = request.GroupBy ?? [];
        var isAggregate = aggregates.Count > 0 || groupBy.Count > 0;
        var fields = QueryFieldCatalog.Build(entity);
        if (isAggregate && request.Projection?.Any(item =>
                item is not null
                && fields.TryGetValue(item.FieldId, out var metadata)
                && metadata.IsDerived) == true)
        {
            throw QueryException.Unprocessable(
                QueryErrorCodes.QueryDerivedFieldUnsupported,
                "Computed display fields cannot be projected from aggregate queries.");
        }

        var decision = await AuthorizeAsync(entity, principal, isAggregate, cache, cancellationToken)
            .ConfigureAwait(false);
        if (isAggregate && request.Relationships is { Count: > 0 })
        {
            // Aggregate compilation never joins related entities; silently ignoring the
            // relationship would drop its scope/filter semantics. Reject explicitly.
            throw QueryException.Unprocessable(
                QueryErrorCodes.QueryAggregateInvalid,
                "Relationship queries are not supported in aggregate queries.");
        }

        var projection = ValidateProjection(request.Projection, fields, decision.FieldPolicies, "projection");
        var filter = ParseAndValidateFilter(request.Filter, fields, decision.FieldPolicies, "filter");
        ValidateGroupBy(groupBy, fields, decision.FieldPolicies);
        ValidateAggregates(aggregates, fields, decision.FieldPolicies, groupBy, filter);
        ValidateSort(request.Sort, fields, decision.FieldPolicies);
        var pagination = ValidatePagination(request.Pagination);

        var relationships = await ValidateRelationshipsAsync(
            applicationCode,
            entity.EntityCode,
            [entity.EntityCode],
            request.Relationships,
            isAggregate,
            principal,
            depth: 1,
            cache,
            cancellationToken).ConfigureAwait(false);

        var policyRevisionAfter = await ReadPolicyRevisionAsync(application.Id, cancellationToken).ConfigureAwait(false);
        if (policyRevisionBefore is { } beforeRevision
            && policyRevisionAfter is { } afterRevision
            && beforeRevision != afterRevision)
        {
            throw AuthorizationException.Indeterminate(
                "Authorization policy changed while the query plan was being validated.");
        }

        return new ValidatedQueryPlan(
            ApplicationDbId: entity.ApplicationDbId,
            ApplicationCode: entity.ApplicationCode,
            EntityDbId: entity.EntityDbId,
            EntityCode: entity.EntityCode,
            IsAggregate: isAggregate,
            Projection: projection,
            Relationships: relationships,
            Filter: filter,
            GroupBy: groupBy,
            Aggregates: aggregates,
            Sort: request.Sort ?? [],
            PaginationMode: pagination.Mode,
            Page: pagination.Page,
            PageSize: pagination.PageSize,
            Cursor: pagination.Cursor,
            Principal: principal,
            RecordScope: decision.RecordScope,
            FieldPolicies: decision.FieldPolicies,
            Fields: fields,
            EntityDefinitionVersion: entity.DefinitionVersion,
            AuthorizationPolicyRevision: policyRevisionAfter ?? 0,
            AuthorizationPolicyRevisionVerified: policyRevisionAfter.HasValue);
    }

    private async Task<long?> ReadPolicyRevisionAsync(
        Guid applicationId,
        CancellationToken cancellationToken)
    {
        if (_policyStore is null)
            return null;

        try
        {
            var revision = await _policyStore.GetPolicyRevisionAsync(applicationId, cancellationToken)
                .ConfigureAwait(false);
            if (revision < 0)
                throw AuthorizationException.Indeterminate("Authorization policy revision is invalid.");
            return revision;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AuthorizationException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw AuthorizationException.ResourceIndeterminate(
                "Authorization policy revision could not be verified.",
                exception);
        }
    }

    private async Task<ResolvedEntityDefinition> ResolveEntityAsync(
        string applicationCode,
        string entityCode,
        ResolutionCache cache,
        CancellationToken cancellationToken)
    {
        if (cache.Entities.TryGetValue(entityCode, out var cached))
        {
            return cached;
        }

        ResolvedEntityDefinition entity;
        try
        {
            entity = await _identityResolver
                .ResolvePublishedEntityAsync(applicationCode, entityCode, version: null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BusinessDataException ex)
        {
            throw MapEntityResolutionException(ex, entityCode);
        }

        if (!string.Equals(entity.Status, DefinitionLifecycleStatus.Published, StringComparison.Ordinal))
        {
            throw QueryException.Unprocessable(
                QueryErrorCodes.QueryEntityNotPublished,
                $"Entity '{entityCode}' is in status '{entity.Status}' and cannot be queried.");
        }

        cache.Entities[entityCode] = entity;
        return entity;
    }

    private async Task<ResolvedRelationshipDefinition> ResolveRelationshipAsync(
        string applicationCode,
        string relationshipCode,
        CancellationToken cancellationToken)
    {
        ResolvedRelationshipDefinition relationship;
        try
        {
            relationship = await _identityResolver
                .ResolvePublishedRelationshipAsync(applicationCode, relationshipCode, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BusinessDataException ex)
        {
            throw MapRelationshipResolutionException(ex, relationshipCode);
        }

        if (!string.Equals(relationship.Status, DefinitionLifecycleStatus.Published, StringComparison.Ordinal))
        {
            throw QueryException.Unprocessable(
                QueryErrorCodes.QueryEntityNotPublished,
                $"Relationship '{relationshipCode}' is in status '{relationship.Status}' and cannot be queried.");
        }

        return relationship;
    }

    private async Task<AuthorizationDecision> AuthorizeAsync(
        ResolvedEntityDefinition entity,
        PrincipalContext principal,
        bool requireAggregate,
        ResolutionCache cache,
        CancellationToken cancellationToken)
    {
        var key = (entity.EntityCode, requireAggregate);
        if (cache.Decisions.TryGetValue(key, out var cached))
        {
            return cached;
        }

        AuthorizationDecision decision;
        try
        {
            decision = await _pdp.EvaluateAsync(
                new AuthorizationRequest(
                    principal,
                    entity.ApplicationDbId,
                    entity.ApplicationCode,
                    entity.EntityCode,
                    ActionRead,
                    RequireAggregate: requireAggregate),
                cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorizationException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Indeterminate,
                $"Authorization evaluation failed for entity '{entity.EntityCode}'.",
                403,
                innerException: ex);
        }

        if (!decision.IsPermitted)
        {
            if (decision.Decision == AuthorizationDecisionType.Indeterminate)
            {
                throw AuthorizationException.Indeterminate(
                    $"Authorization for entity '{entity.EntityCode}' is indeterminate.");
            }

            if (HasReason(decision, AuthorizationErrorCodes.AggregateForbidden))
            {
                throw AuthorizationException.Forbidden(
                    AuthorizationErrorCodes.AggregateForbidden,
                    $"Aggregate queries are not permitted for entity '{entity.EntityCode}'.");
            }

            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.Forbidden,
                $"Principal is not permitted to read entity '{entity.EntityCode}'.");
        }

        if (requireAggregate && !decision.AllowAggregate)
        {
            throw AuthorizationException.Forbidden(
                AuthorizationErrorCodes.AggregateForbidden,
                $"Aggregate queries are not permitted for entity '{entity.EntityCode}'.");
        }

        cache.Decisions[key] = decision;
        return decision;
    }

    private static IReadOnlyList<QueryProjectionItem> ValidateProjection(
        IReadOnlyList<QueryProjectionItem>? projection,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields,
        IReadOnlyDictionary<string, FieldPolicyRule> policies,
        string context,
        bool allowDerived = true)
    {
        if (projection is null)
        {
            return [];
        }

        if (projection.Count > QueryContractConstants.MaxProjectionFields)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryBudgetExceeded,
                $"Projection exceeds the maximum of {QueryContractConstants.MaxProjectionFields} fields.");
        }

        var result = new List<QueryProjectionItem>(projection.Count);
        var seenAliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in projection)
        {
            if (item is null)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"Projection item in {context} must not be null.");
            }

            EnsureIdentifier(item.FieldId, $"{context}.field_id");
            if (item.Alias is not null)
            {
                EnsureAlias(item.Alias, $"{context}.alias");
                if (!seenAliases.Add(item.Alias))
                {
                    throw QueryException.BadRequest(
                        QueryErrorCodes.QuerySchemaInvalid,
                        $"Duplicate projection alias '{item.Alias}' in {context}.");
                }
            }

            if (allowDerived)
                EnsureFieldExists(item.FieldId, fields, context);
            else
                EnsureFieldNotDerived(item.FieldId, fields, context);
            EnsureFieldReadable(item.FieldId, policies, context);
            EnsureFieldUsage(item.FieldId, policies, AuthorizationContractConstants.FieldUsageRead, context);
            result.Add(item);
        }

        return result;
    }

    private FilterNode? ParseAndValidateFilter(
        JsonElement? filter,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields,
        IReadOnlyDictionary<string, FieldPolicyRule> policies,
        string context)
    {
        var ast = _filterParser.Parse(filter);
        if (ast is null)
        {
            return null;
        }

        ValidateFilterNode(ast, fields, policies, context);
        return ast;
    }

    private static void ValidateFilterNode(
        FilterNode node,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields,
        IReadOnlyDictionary<string, FieldPolicyRule> policies,
        string context)
    {
        switch (node)
        {
            case FilterGroupNode group:
                foreach (var child in group.Conditions)
                {
                    ValidateFilterNode(child, fields, policies, context);
                }

                break;

            case FilterConditionNode condition:
                EnsureIdentifier(condition.FieldId, $"{context}.field_id");
                EnsureFieldNotDerived(condition.FieldId, fields, context);
                EnsureFieldReadable(condition.FieldId, policies, context);
                EnsureFieldUsage(condition.FieldId, policies, AuthorizationContractConstants.FieldUsageFilter, context);
                break;

            default:
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"Unsupported filter node in {context}.");
        }
    }

    private static void ValidateGroupBy(
        IReadOnlyList<string> groupBy,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields,
        IReadOnlyDictionary<string, FieldPolicyRule> policies)
    {
        if (groupBy.Count > QueryContractConstants.MaxGroupByFields)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryBudgetExceeded,
                $"Group_by exceeds the maximum of {QueryContractConstants.MaxGroupByFields} fields.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fieldId in groupBy)
        {
            EnsureIdentifier(fieldId, "group_by");
            if (!seen.Add(fieldId))
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"Duplicate group_by field '{fieldId}'.");
            }

            EnsureFieldNotDerived(fieldId, fields, "group_by");
            EnsureFieldReadable(fieldId, policies, "group_by");
            EnsureFieldUsage(fieldId, policies, AuthorizationContractConstants.FieldUsageRead, "group_by");
        }
    }

    private static void ValidateAggregates(
        IReadOnlyList<AggregateSpec> aggregates,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields,
        IReadOnlyDictionary<string, FieldPolicyRule> policies,
        IReadOnlyList<string> groupBy,
        FilterNode? rootFilter)
    {
        if (aggregates.Count > QueryContractConstants.MaxAggregates)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryBudgetExceeded,
                $"Aggregates exceed the maximum of {QueryContractConstants.MaxAggregates} entries.");
        }

        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var aggregate in aggregates)
        {
            if (aggregate is null)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Aggregate entry must not be null.");
            }

            EnsureAlias(aggregate.Alias, "aggregates.alias");
            if (!aliases.Add(aggregate.Alias))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryAggregateInvalid,
                    $"Duplicate aggregate alias '{aggregate.Alias}'.");
            }

            if (string.IsNullOrEmpty(aggregate.Function)
                || !QueryContractConstants.AllowedAggregateFunctions.Contains(aggregate.Function))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryAggregateInvalid,
                    $"Aggregate function '{aggregate.Function}' is not supported.");
            }

            var isCount = string.Equals(aggregate.Function, "count", StringComparison.Ordinal);
            if (aggregate.FieldId is null)
            {
                if (isCount)
                {
                    continue;
                }

                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryAggregateInvalid,
                    $"Aggregate function '{aggregate.Function}' requires a field_id.");
            }

            EnsureIdentifier(aggregate.FieldId, "aggregates.field_id");
            var metadata = EnsureFieldNotDerived(aggregate.FieldId, fields, "aggregates");
            EnsureFieldReadable(aggregate.FieldId, policies, "aggregates");
            EnsureFieldUsage(aggregate.FieldId, policies, AuthorizationContractConstants.FieldUsageAggregate, "aggregates");

            if (isCount)
            {
                continue;
            }

            var isSumOrAvg = string.Equals(aggregate.Function, "sum", StringComparison.Ordinal)
                || string.Equals(aggregate.Function, "avg", StringComparison.Ordinal);
            if (!isSumOrAvg)
            {
                continue;
            }

            if (!NumericAggregateTypes.Contains(metadata.LogicalType))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryAggregateInvalid,
                    $"Aggregate function '{aggregate.Function}' requires a numeric field, but '{aggregate.FieldId}' is '{metadata.LogicalType}'.");
            }

            if (string.Equals(metadata.LogicalType, QueryFieldCatalog.MoneyLogicalType, StringComparison.Ordinal))
            {
                EnsureMoneyCurrencySafe(aggregate.FieldId, groupBy, rootFilter);
            }
        }
    }

    private static void EnsureMoneyCurrencySafe(
        string moneyFieldId,
        IReadOnlyList<string> groupBy,
        FilterNode? rootFilter)
    {
        var currencyFieldId = moneyFieldId + QueryFieldCatalog.CurrencyDimensionSuffix;
        foreach (var fieldId in groupBy)
        {
            if (string.Equals(fieldId, moneyFieldId, StringComparison.Ordinal)
                || string.Equals(fieldId, currencyFieldId, StringComparison.Ordinal)
                || string.Equals(fieldId, QueryFieldCatalog.CurrencyFieldId, StringComparison.Ordinal))
            {
                return;
            }
        }

        if (rootFilter is not null && TryResolveLockedCurrency(rootFilter, moneyFieldId, out _))
        {
            return;
        }

        throw QueryException.Unprocessable(
            QueryErrorCodes.QueryCurrencyMixingForbidden,
            $"Money field '{moneyFieldId}' cannot be aggregated without mixing currencies; " +
            $"group by its currency dimension ('{currencyFieldId}') or lock a single currency in the top-level filter.");
    }

    private static bool TryResolveLockedCurrency(FilterNode node, string moneyFieldId, out string? currency)
    {
        currency = null;
        switch (node)
        {
            case FilterConditionNode condition:
                return TryResolveConditionCurrency(condition, moneyFieldId, out currency);

            case FilterGroupNode { Operator: "and" } group:
                foreach (var child in group.Conditions)
                {
                    if (TryResolveLockedCurrency(child, moneyFieldId, out var childCurrency))
                    {
                        currency = childCurrency;
                        return true;
                    }
                }

                return false;

            case FilterGroupNode { Operator: "or" } group:
                string? shared = null;
                foreach (var child in group.Conditions)
                {
                    if (!TryResolveLockedCurrency(child, moneyFieldId, out var childCurrency)
                        || childCurrency is null)
                    {
                        return false;
                    }

                    if (shared is null)
                    {
                        shared = childCurrency;
                    }
                    else if (!string.Equals(shared, childCurrency, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }

                if (shared is null)
                {
                    return false;
                }

                currency = shared;
                return true;

            default:
                return false;
        }
    }

    private static bool TryResolveConditionCurrency(
        FilterConditionNode condition,
        string moneyFieldId,
        out string? currency)
    {
        currency = null;
        var currencyFieldId = moneyFieldId + QueryFieldCatalog.CurrencyDimensionSuffix;
        var isCurrencyDimension = string.Equals(condition.FieldId, currencyFieldId, StringComparison.Ordinal)
            || string.Equals(condition.FieldId, QueryFieldCatalog.CurrencyFieldId, StringComparison.Ordinal);

        if (isCurrencyDimension)
        {
            if (string.Equals(condition.Operator, "eq", StringComparison.Ordinal))
            {
                return TryReadCurrencyCode(condition.Value, out currency);
            }

            if (string.Equals(condition.Operator, "in", StringComparison.Ordinal))
            {
                return TryReadSingleCurrencyFromValues(condition.Values, out currency);
            }

            return false;
        }

        if (!string.Equals(condition.FieldId, moneyFieldId, StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(condition.Operator, "eq", StringComparison.Ordinal))
        {
            return TryReadCurrencyFromMoneyObject(condition.Value, out currency);
        }

        if (string.Equals(condition.Operator, "in", StringComparison.Ordinal)
            || string.Equals(condition.Operator, "between", StringComparison.Ordinal))
        {
            if (condition.Values is null || condition.Values.Count == 0)
            {
                return false;
            }

            string? shared = null;
            foreach (var value in condition.Values)
            {
                if (!TryReadCurrencyFromMoneyObject(value, out var childCurrency) || childCurrency is null)
                {
                    return false;
                }

                if (shared is null)
                {
                    shared = childCurrency;
                }
                else if (!string.Equals(shared, childCurrency, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            if (shared is null)
            {
                return false;
            }

            currency = shared;
            return true;
        }

        return false;
    }

    private static bool TryReadCurrencyCode(JsonElement? value, out string? currency)
    {
        currency = null;
        if (value is null)
        {
            return false;
        }

        var element = value.Value;
        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var code = element.GetString();
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        currency = code;
        return true;
    }

    private static bool TryReadSingleCurrencyFromValues(IReadOnlyList<JsonElement>? values, out string? currency)
    {
        currency = null;
        if (values is null || values.Count == 0)
        {
            return false;
        }

        string? shared = null;
        foreach (var value in values)
        {
            if (!TryReadCurrencyCode(value, out var code) || code is null)
            {
                return false;
            }

            if (shared is null)
            {
                shared = code;
            }
            else if (!string.Equals(shared, code, StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (shared is null)
        {
            return false;
        }

        currency = shared;
        return true;
    }

    private static bool TryReadCurrencyFromMoneyObject(JsonElement? value, out string? currency)
    {
        currency = null;
        if (value is null)
        {
            return false;
        }

        var element = value.Value;
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("currency", out var currencyElement)
            || currencyElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var code = currencyElement.GetString();
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        currency = code;
        return true;
    }

    private static void ValidateSort(
        IReadOnlyList<SortSpec>? sort,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields,
        IReadOnlyDictionary<string, FieldPolicyRule> policies)
    {
        if (sort is null)
        {
            return;
        }

        if (sort.Count > QueryContractConstants.MaxSortFields)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryBudgetExceeded,
                $"Sort exceeds the maximum of {QueryContractConstants.MaxSortFields} fields.");
        }

        foreach (var item in sort)
        {
            if (item is null)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Sort item must not be null.");
            }

            EnsureIdentifier(item.FieldId, "sort.field_id");
            if (item.Direction is null
                || !QueryContractConstants.AllowedSortDirections.Contains(item.Direction))
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySortInvalid,
                    $"Sort direction '{item.Direction}' is not supported; expected 'asc' or 'desc'.");
            }

            EnsureFieldNotDerived(item.FieldId, fields, "sort");
            EnsureFieldReadable(item.FieldId, policies, "sort");
            EnsureFieldUsage(item.FieldId, policies, AuthorizationContractConstants.FieldUsageSort, "sort");
        }
    }

    private static PaginationValues ValidatePagination(PaginationSpec? pagination)
    {
        var mode = pagination?.Mode ?? QueryContractConstants.PaginationOffset;
        if (!string.Equals(mode, QueryContractConstants.PaginationOffset, StringComparison.Ordinal)
            && !string.Equals(mode, QueryContractConstants.PaginationCursor, StringComparison.Ordinal))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryPaginationInvalid,
                $"Pagination mode '{mode}' is not supported.");
        }

        var page = pagination?.Page ?? 1;
        if (page < 1)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryPaginationInvalid,
                "Pagination page must be greater than or equal to 1.");
        }

        var pageSize = pagination?.PageSize ?? QueryContractConstants.DefaultPageSize;
        if (pageSize < 1 || pageSize > QueryContractConstants.MaxPageSize)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryPaginationInvalid,
                $"Pagination page_size must be between 1 and {QueryContractConstants.MaxPageSize}.");
        }

        var cursor = pagination?.Cursor;
        if (cursor is not null && cursor.Length > CursorMaxLength)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryPaginationInvalid,
                $"Pagination cursor exceeds the maximum length of {CursorMaxLength} characters.");
        }

        return new PaginationValues(mode, page, pageSize, cursor);
    }

    private async Task<IReadOnlyList<QueryRelationshipPlan>> ValidateRelationshipsAsync(
        string applicationCode,
        string parentEntityCode,
        IReadOnlyList<string> pathEntityCodes,
        IReadOnlyList<QueryRelationshipSpec>? specs,
        bool isAggregate,
        PrincipalContext principal,
        int depth,
        ResolutionCache cache,
        CancellationToken cancellationToken)
    {
        if (specs is null || specs.Count == 0)
        {
            return [];
        }

        if (depth > QueryContractConstants.MaxRelationDepth)
        {
            throw QueryException.Unprocessable(
                QueryErrorCodes.QueryRelationshipDepthExceeded,
                $"Relationship nesting depth exceeds the maximum of {QueryContractConstants.MaxRelationDepth}.");
        }

        if (specs.Count > QueryContractConstants.MaxRelationshipsPerLevel)
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryBudgetExceeded,
                $"Relationship count exceeds the maximum of {QueryContractConstants.MaxRelationshipsPerLevel} per level.");
        }

        var plans = new List<QueryRelationshipPlan>(specs.Count);
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var spec in specs)
        {
            if (spec is null)
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    "Relationship item must not be null.");
            }

            EnsureIdentifier(spec.RelationshipId, "relationships.relationship_id");
            EnsureAlias(spec.Alias, "relationships.alias");
            if (!aliases.Add(spec.Alias))
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"Duplicate relationship alias '{spec.Alias}'.");
            }

            var relationship = await ResolveRelationshipAsync(applicationCode, spec.RelationshipId, cancellationToken)
                .ConfigureAwait(false);

            bool parentIsSource;
            if (string.Equals(relationship.SourceEntityCode, parentEntityCode, StringComparison.Ordinal))
            {
                parentIsSource = true;
            }
            else if (string.Equals(relationship.TargetEntityCode, parentEntityCode, StringComparison.Ordinal))
            {
                parentIsSource = false;
            }
            else
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QueryRelationshipNotFound,
                    $"Relationship '{spec.RelationshipId}' does not connect entity '{parentEntityCode}'.");
            }

            var targetEntityCode = parentIsSource ? relationship.TargetEntityCode : relationship.SourceEntityCode;
            if (pathEntityCodes.Any(code => string.Equals(code, targetEntityCode, StringComparison.Ordinal)))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryRelationshipCycle,
                    $"Relationship '{spec.RelationshipId}' introduces a cycle back to entity '{targetEntityCode}'.");
            }

            var mode = string.IsNullOrEmpty(spec.Mode)
                ? QueryContractConstants.RelationModeProject
                : spec.Mode;
            if (!string.Equals(mode, QueryContractConstants.RelationModeProject, StringComparison.Ordinal)
                && !string.Equals(mode, QueryContractConstants.RelationModeExists, StringComparison.Ordinal))
            {
                throw QueryException.BadRequest(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"Relationship mode '{mode}' is not supported; expected 'project' or 'exists'.");
            }

            if (string.Equals(mode, QueryContractConstants.RelationModeProject, StringComparison.Ordinal)
                && IsToManyRelationship(relationship.RelationshipType, parentIsSource))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryFanoutRisk,
                    $"Relationship '{spec.RelationshipId}' is to-many from entity '{parentEntityCode}' and must use mode 'exists' to prevent row fan-out.");
            }

            var targetEntity = await ResolveEntityAsync(applicationCode, targetEntityCode, cache, cancellationToken)
                .ConfigureAwait(false);
            var targetDecision = await AuthorizeAsync(targetEntity, principal, isAggregate, cache, cancellationToken)
                .ConfigureAwait(false);
            var targetFields = QueryFieldCatalog.Build(targetEntity);
            var context = $"relationship '{spec.Alias}'";

            var projection = ValidateProjection(
                spec.Projection,
                targetFields,
                targetDecision.FieldPolicies,
                context,
                allowDerived: false);
            var filter = ParseAndValidateFilter(spec.Filter, targetFields, targetDecision.FieldPolicies, context);

            var childPath = new List<string>(pathEntityCodes.Count + 1);
            childPath.AddRange(pathEntityCodes);
            childPath.Add(targetEntityCode);

            var children = await ValidateRelationshipsAsync(
                applicationCode,
                targetEntityCode,
                childPath,
                spec.Relationships,
                isAggregate,
                principal,
                depth + 1,
                cache,
                cancellationToken).ConfigureAwait(false);

            plans.Add(new QueryRelationshipPlan(
                Alias: spec.Alias,
                RelationshipCode: relationship.RelationshipCode,
                RelationshipDbId: relationship.RelationshipDbId,
                RelationshipType: relationship.RelationshipType,
                Mode: mode,
                SourceEntityCode: relationship.SourceEntityCode,
                SourceEntityDbId: relationship.SourceEntityDbId,
                TargetEntityCode: relationship.TargetEntityCode,
                TargetEntityDbId: relationship.TargetEntityDbId,
                TargetFieldId: relationship.TargetFieldId,
                JoinFromParentAsSource: parentIsSource,
                Projection: projection,
                Filter: filter,
                AuthorizedScope: targetDecision.RecordScope,
                FieldPolicies: targetDecision.FieldPolicies,
                TargetFields: targetFields,
                Children: children));
        }

        return plans;
    }

    private static bool IsToManyRelationship(string relationshipType, bool parentIsSource) => relationshipType switch
    {
        RelationshipOneToOne => false,
        RelationshipManyToOne => !parentIsSource,
        RelationshipOneToMany => parentIsSource,
        RelationshipManyToMany => true,
        _ => true
    };

    private static QueryFieldMetadata EnsureFieldExists(
        string fieldId,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields,
        string context)
    {
        if (!fields.TryGetValue(fieldId, out var metadata))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QueryFieldUnknown,
                $"Field '{fieldId}' is not defined for the queried entity ({context}).");
        }

        return metadata;
    }

    private static QueryFieldMetadata EnsureFieldNotDerived(
        string fieldId,
        IReadOnlyDictionary<string, QueryFieldMetadata> fields,
        string context)
    {
        var metadata = EnsureFieldExists(fieldId, fields, context);
        if (metadata.IsDerived)
        {
            throw QueryException.Unprocessable(
                QueryErrorCodes.QueryDerivedFieldUnsupported,
                $"Computed/derived field '{fieldId}' cannot be used for filtering, sorting, grouping, aggregation or relationship projection ({context}).");
        }

        return metadata;
    }

    private static void EnsureFieldReadable(
        string fieldId,
        IReadOnlyDictionary<string, FieldPolicyRule> policies,
        string context)
    {
        if (policies.TryGetValue(fieldId, out var rule)
            && rule.Level is FieldPermissionLevel.Hidden or FieldPermissionLevel.WriteOnly)
        {
            throw QueryException.Forbidden(
                QueryErrorCodes.QueryFieldForbidden,
                $"Field '{fieldId}' is not readable ({rule.Level}) in {context}.");
        }
    }

    /// <summary>
    /// Enforces the optional per-field usage whitelist. A rule without <c>usages</c> keeps the
    /// legacy level-only behaviour; a rule with <c>usages</c> permits only the listed usages.
    /// The base read check (<see cref="EnsureFieldReadable"/>) is always applied first.
    /// </summary>
    private static void EnsureFieldUsage(
        string fieldId,
        IReadOnlyDictionary<string, FieldPolicyRule> policies,
        string usage,
        string context)
    {
        if (!policies.TryGetValue(fieldId, out var rule))
        {
            return;
        }

        // Masked values may be displayed only after masking. Filtering, sorting,
        // grouping, aggregation or export against the raw value would create an inference
        // channel even when the read projection itself is masked.
        if (rule.Level == FieldPermissionLevel.Masked
            && !string.Equals(usage, AuthorizationContractConstants.FieldUsageRead, StringComparison.Ordinal))
        {
            throw QueryException.Forbidden(
                QueryErrorCodes.QueryFieldUsageForbidden,
                $"Masked field '{fieldId}' is not permitted for usage '{usage}' in {context}.");
        }

        if (rule.Usages is not null
            && !rule.Usages.Contains(usage, StringComparer.Ordinal))
        {
            throw QueryException.Forbidden(
                QueryErrorCodes.QueryFieldUsageForbidden,
                $"Field '{fieldId}' is not permitted for usage '{usage}' in {context}.");
        }
    }

    private static void EnsureIdentifier(string? value, string name)
    {
        if (string.IsNullOrEmpty(value) || !IdentifierPattern.IsMatch(value))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                $"'{name}' must match ^[a-z][a-z0-9_]{{0,149}}$.");
        }
    }

    private static void EnsureAlias(string? value, string name)
    {
        if (string.IsNullOrEmpty(value) || !AliasPattern.IsMatch(value))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                $"'{name}' must match ^[a-z][a-z0-9_]{{0,63}}$.");
        }
    }

    private static bool HasReason(AuthorizationDecision decision, string reasonCode)
        => decision.ReasonCodes.Any(code => string.Equals(code, reasonCode, StringComparison.Ordinal));

    private static QueryException MapEntityResolutionException(BusinessDataException ex, string entityCode)
    {
        if (ex.Code == BusinessDataErrorCodes.EntityDefinitionNotFound
            || ex.Code == BusinessDataErrorCodes.ApplicationNotFound)
        {
            return QueryException.NotFound(
                QueryErrorCodes.QueryEntityNotFound,
                $"Entity '{entityCode}' was not found.");
        }

        if (ex.Code == BusinessDataErrorCodes.EntityDefinitionNotPublished)
        {
            return QueryException.Unprocessable(
                QueryErrorCodes.QueryEntityNotPublished,
                $"Entity '{entityCode}' is not published.");
        }

        return new QueryException(
            QueryErrorCodes.QueryEntityNotFound,
            $"Entity '{entityCode}' could not be resolved: {ex.Message}",
            ex.HttpStatusCode >= 400 ? ex.HttpStatusCode : 404,
            innerException: ex);
    }

    private static QueryException MapRelationshipResolutionException(BusinessDataException ex, string relationshipCode)
    {
        if (ex.Code == BusinessDataErrorCodes.RelationshipNotFound
            || ex.Code == BusinessDataErrorCodes.ApplicationNotFound)
        {
            return QueryException.NotFound(
                QueryErrorCodes.QueryRelationshipNotFound,
                $"Relationship '{relationshipCode}' was not found.");
        }

        if (ex.Code == BusinessDataErrorCodes.EntityDefinitionNotPublished)
        {
            return QueryException.Unprocessable(
                QueryErrorCodes.QueryEntityNotPublished,
                $"Relationship '{relationshipCode}' is not published.");
        }

        return new QueryException(
            QueryErrorCodes.QueryRelationshipNotFound,
            $"Relationship '{relationshipCode}' could not be resolved: {ex.Message}",
            ex.HttpStatusCode >= 400 ? ex.HttpStatusCode : 404,
            innerException: ex);
    }

    private sealed record PaginationValues(string Mode, int Page, int PageSize, string? Cursor);

    private sealed class ResolutionCache
    {
        public Dictionary<string, ResolvedEntityDefinition> Entities { get; } = new(StringComparer.Ordinal);

        public Dictionary<(string EntityCode, bool RequireAggregate), AuthorizationDecision> Decisions { get; } = new();
    }
}
