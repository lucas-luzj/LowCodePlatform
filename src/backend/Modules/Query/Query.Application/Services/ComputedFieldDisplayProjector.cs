using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Application.Computation;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Evaluation;
using LowCodePlatform.Expressions.Engine.Parsing;
using LowCodePlatform.Expressions.Engine.Functions;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Services;

/// <summary>
/// BQM display-mode projection adapter. It loads only the exact published Definition snapshot,
/// obtains A3 approval for the complete local dependency closure before SQL execution, intersects
/// the returned record scope, and evaluates the shared ComputedFieldV2 engine over the authorized
/// values. It never resolves relationships or aggregates itself; those remain fail-closed.
/// </summary>
public sealed class ComputedFieldDisplayProjector
{
    private static readonly ComputedFieldV2ExpressionParser Parser = new();
    private static readonly ComputedFieldV2Evaluator Evaluator = new();
    private static readonly IReadOnlyDictionary<string, ExpressionValue> EmptyInputs =
        new Dictionary<string, ExpressionValue>(StringComparer.Ordinal);
    private static readonly ExpressionEvaluationBudget EvaluationBudget = new(
        MaxSteps: 256,
        MaxDuration: TimeSpan.FromMilliseconds(50),
        MaxDepth: 16,
        MaxNodes: 128);

    private readonly IDefinitionRepository _definitions;
    private readonly IComputedFieldAuthorizationEvaluator _authorization;
    private readonly IAuthorizationPolicyStore _policyStore;
    private readonly IExpressionFunctionRegistry _functions;
    private readonly ICanonicalJsonHasher _hasher;

    public ComputedFieldDisplayProjector(
        IDefinitionRepository definitions,
        IComputedFieldAuthorizationEvaluator authorization,
        IAuthorizationPolicyStore policyStore,
        IExpressionFunctionRegistry functions,
        ICanonicalJsonHasher hasher)
    {
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
        _policyStore = policyStore ?? throw new ArgumentNullException(nameof(policyStore));
        _functions = functions ?? throw new ArgumentNullException(nameof(functions));
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
    }

    public async Task<ComputedFieldDisplayPlan?> PrepareAsync(
        ValidatedQueryPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var requestedFieldIds = plan.Projection
            .Where(item => item is not null
                && plan.Fields.TryGetValue(item.FieldId, out var metadata)
                && metadata.IsDerived)
            .Select(item => item.FieldId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (requestedFieldIds.Length == 0)
            return null;

        if (!plan.AuthorizationPolicyRevisionVerified)
        {
            throw QueryException.Forbidden(
                QueryErrorCodes.QueryFieldUsageForbidden,
                "Computed display projection requires a verified authorization policy revision.");
        }

        var snapshot = await _definitions.GetComputedDefinitionSnapshotAsync(
            plan.ApplicationCode,
            plan.EntityCode,
            plan.EntityDefinitionVersion,
            cancellationToken).ConfigureAwait(false);

        if (snapshot is null
            || snapshot.DefinitionVersion != plan.EntityDefinitionVersion
            || !string.Equals(snapshot.ApplicationId, plan.ApplicationCode, StringComparison.Ordinal)
            || !string.Equals(snapshot.EntityId, plan.EntityCode, StringComparison.Ordinal)
            || !string.Equals(snapshot.SchemaVersion, ComputedDefinitionSnapshotBuilder.SnapshotSchemaVersion, StringComparison.Ordinal)
            || !TryReadString(snapshot.Snapshot, "snapshot_id", out var snapshotIdText)
            || !Guid.TryParse(snapshotIdText, out var snapshotId)
            || snapshotId != snapshot.SnapshotId
            || !TryReadString(snapshot.Snapshot, "definition_content_hash", out var definitionContentHash)
            || !System.Text.RegularExpressions.Regex.IsMatch(definitionContentHash, "^sha256:[a-f0-9]{64}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            || !string.Equals(_hasher.ComputeSha256(snapshot.Snapshot), snapshot.SnapshotHash, StringComparison.Ordinal))
        {
            throw SnapshotUnavailable();
        }

        var root = snapshot.Snapshot;
        if (root.ValueKind != JsonValueKind.Object
            || !TryReadString(root, "schema_version", out var snapshotSchemaVersion)
            || !string.Equals(snapshotSchemaVersion, ComputedDefinitionSnapshotBuilder.SnapshotSchemaVersion, StringComparison.Ordinal)
            || !TryReadString(root, "application_id", out var snapshotApplicationId)
            || !string.Equals(snapshotApplicationId, plan.ApplicationCode, StringComparison.Ordinal)
            || !TryReadString(root, "entity_id", out var snapshotEntityId)
            || !string.Equals(snapshotEntityId, plan.EntityCode, StringComparison.Ordinal)
            || !root.TryGetProperty("definition_version", out var definitionVersionElement)
            || !definitionVersionElement.TryGetInt32(out var snapshotDefinitionVersion)
            || snapshotDefinitionVersion != plan.EntityDefinitionVersion
            || !TryReadString(root, "definition_schema_version", out var definitionSchemaVersion)
            || !string.Equals(definitionSchemaVersion, "1.1.0", StringComparison.Ordinal)
            || !TryReadString(root, "validator_compatibility_version", out var validatorVersion)
            || !string.Equals(validatorVersion, "1.1.0", StringComparison.Ordinal)
            || !root.TryGetProperty("registry", out var registry)
            || registry.ValueKind != JsonValueKind.Object
            || !TryReadString(registry, "registry_id", out var registryId)
            || !string.Equals(registryId, "function-registry", StringComparison.Ordinal)
            || !registry.TryGetProperty("registry_version", out var registryVersionElement)
            || !registryVersionElement.TryGetInt32(out var registryVersion)
            || registryVersion != _functions.RegistryVersion
            || !TryReadString(registry, "content_hash", out var registryHash)
            || !string.Equals(registryHash, JsonExpressionFunctionRegistryLoader.GetEmbeddedDefaultContentHash(), StringComparison.Ordinal)
            || !root.TryGetProperty("engine_semantic_version", out var engineElement)
            || engineElement.ValueKind != JsonValueKind.String
            || !string.Equals(engineElement.GetString(), ComputedDefinitionSnapshotBuilder.EngineSemanticVersion, StringComparison.Ordinal)
            || !root.TryGetProperty("computed_fields", out var computedElements)
            || computedElements.ValueKind != JsonValueKind.Array
            || !root.TryGetProperty("dependency_fields", out var dependencyElements)
            || dependencyElements.ValueKind != JsonValueKind.Array)
        {
            throw SnapshotUnavailable();
        }

        var engineVersion = engineElement.GetString()!;
        var computedFields = new Dictionary<string, ComputedFieldRuntimeDefinition>(StringComparer.Ordinal);
        foreach (var item in computedElements.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !TryReadString(item, "field_id", out var fieldId)
                || !TryReadString(item, "mode", out var mode)
                || !TryReadString(item, "computed_schema_version", out var computedSchemaVersion)
                || !string.Equals(computedSchemaVersion, "1.0.0", StringComparison.Ordinal)
                || !TryReadString(item, "expression_profile", out var expressionProfile)
                || !string.Equals(expressionProfile, ComputedDefinitionSnapshotBuilder.ExpressionProfile, StringComparison.Ordinal)
                || !item.TryGetProperty("expression_version", out var expressionVersionElement)
                || !expressionVersionElement.TryGetInt32(out var expressionVersion)
                || expressionVersion != 2
                || !item.TryGetProperty("expression", out var expressionElement)
                || !item.TryGetProperty("dependency_graph", out var graph)
                || graph.ValueKind != JsonValueKind.Object
                || !graph.TryGetProperty("root_field_id", out var graphRootElement)
                || graphRootElement.ValueKind != JsonValueKind.String
                || !string.Equals(graphRootElement.GetString(), fieldId, StringComparison.Ordinal)
                || !graph.TryGetProperty("acyclic", out var acyclicElement)
                || acyclicElement.ValueKind != JsonValueKind.True
                || !graph.TryGetProperty("engine_semantic_version", out var graphEngineElement)
                || graphEngineElement.ValueKind != JsonValueKind.String
                || !string.Equals(graphEngineElement.GetString(), ComputedDefinitionSnapshotBuilder.EngineSemanticVersion, StringComparison.Ordinal)
                || !item.TryGetProperty("dependency_closure", out var closureElement)
                || closureElement.ValueKind != JsonValueKind.Array
                || !graph.TryGetProperty("topological_order", out var orderElement)
                || orderElement.ValueKind != JsonValueKind.Array)
            {
                throw SnapshotUnavailable();
            }

            var computationMode = mode switch
            {
                "display" => ComputedFieldMode.Display,
                "business" => ComputedFieldMode.Business,
                _ => throw SnapshotUnavailable()
            };

            ExpressionNode expression;
            try
            {
                expression = Parser.Parse(
                    expressionElement,
                    ExpressionParseOptions.ForComputedField(computationMode));
            }
            catch (ExpressionParseException)
            {
                throw SnapshotUnavailable();
            }

            var topologicalOrder = ReadStringArray(orderElement);
            var dependencyClosure = ReadStringArray(closureElement);
            if (topologicalOrder.Count == 0
                || dependencyClosure.Distinct(StringComparer.Ordinal).Count() != dependencyClosure.Count
                || !topologicalOrder.ToHashSet(StringComparer.Ordinal).SetEquals(dependencyClosure)
                || !string.Equals(topologicalOrder[^1], fieldId, StringComparison.Ordinal)
                || topologicalOrder.Distinct(StringComparer.Ordinal).Count() != topologicalOrder.Count
                || !computedFields.TryAdd(fieldId, new ComputedFieldRuntimeDefinition(
                    fieldId,
                    mode,
                    expression,
                    expressionVersion,
                    topologicalOrder)))
            {
                throw SnapshotUnavailable();
            }
        }

        var dependencyFields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var item in dependencyElements.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !TryReadString(item, "field_id", out var fieldId)
                || !item.TryGetProperty("field", out var field)
                || field.ValueKind != JsonValueKind.Object
                || !dependencyFields.TryAdd(fieldId, field.Clone()))
            {
                throw SnapshotUnavailable();
            }
        }

        var requested = new Dictionary<string, AuthorizedComputedField>(StringComparer.Ordinal);
        var recordScopes = new List<RecordScopeAst> { plan.RecordScope };
        foreach (var fieldId in requestedFieldIds)
        {
            if (!computedFields.TryGetValue(fieldId, out var definition)
                || !string.Equals(definition.Mode, "display", StringComparison.Ordinal)
                || !dependencyFields.ContainsKey(fieldId)
                || definition.TopologicalOrder.Any(id => !dependencyFields.ContainsKey(id))
                || definition.TopologicalOrder.Any(id =>
                    !computedFields.ContainsKey(id)
                    && dependencyFields[id].TryGetProperty("computed", out _))
                || definition.TopologicalOrder.Any(id =>
                    computedFields.TryGetValue(id, out var dependency)
                    && !string.Equals(dependency.Mode, "display", StringComparison.Ordinal)))
            {
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QueryDerivedFieldUnsupported,
                    "The requested derived field is not an executable published display field.");
            }

            var dependencyIds = definition.TopologicalOrder
                .Where(id => !string.Equals(id, fieldId, StringComparison.Ordinal))
                .ToArray();
            var decision = await _authorization.EvaluateAsync(
                new ComputedFieldAuthorizationRequest(
                    plan.Principal,
                    plan.ApplicationDbId,
                    plan.ApplicationCode,
                    plan.EntityCode,
                    fieldId,
                    plan.EntityDefinitionVersion,
                    definition.ExpressionVersion,
                    engineVersion,
                    [new ComputedFieldDependencyAuthorizationTarget(plan.EntityCode, dependencyIds)],
                    Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")),
                cancellationToken).ConfigureAwait(false);

            if (!decision.Allowed)
            {
                throw QueryException.Forbidden(
                    QueryErrorCodes.QueryFieldUsageForbidden,
                    "The computed field dependency closure is not authorized.");
            }

            if (decision.PolicyRevision != plan.AuthorizationPolicyRevision)
            {
                throw QueryException.Forbidden(
                    QueryErrorCodes.QueryFieldUsageForbidden,
                    "Authorization policy changed while preparing the computed field projection.");
            }

            if (decision.EntityRecordScopes.Count != 1
                || !string.Equals(decision.EntityRecordScopes[0].EntityCode, plan.EntityCode, StringComparison.Ordinal)
                || decision.EntityRecordScopes[0].RequiresAggregate
                || decision.EntityRecordScopes[0].RecordScope is null)
            {
                throw QueryException.Forbidden(
                    QueryErrorCodes.QueryFieldUsageForbidden,
                    "The computed field dependency scope is incomplete.");
            }

            recordScopes.Add(decision.EntityRecordScopes[0].RecordScope);
            requested.Add(fieldId, new AuthorizedComputedField(definition, decision.Masked));
        }

        long finalPolicyRevision;
        try
        {
            finalPolicyRevision = await _policyStore.GetPolicyRevisionAsync(
                plan.ApplicationDbId,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw AuthorizationException.ResourceIndeterminate(
                "Authorization policy revision could not be revalidated for computed display.",
                exception);
        }

        if (finalPolicyRevision != plan.AuthorizationPolicyRevision)
        {
            throw QueryException.Forbidden(
                QueryErrorCodes.QueryFieldUsageForbidden,
                "Authorization policy changed while preparing the computed field projection.");
        }

        return new ComputedFieldDisplayPlan(
            plan.EntityDefinitionVersion,
            engineVersion,
            RecordScopeAst.Intersection(recordScopes),
            requested,
            computedFields,
            dependencyFields,
            _functions,
            plan.ApplicationDbId,
            plan.AuthorizationPolicyRevision);
    }

    public async Task EnsurePolicyRevisionCurrentAsync(
        ComputedFieldDisplayPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        long currentRevision;
        try
        {
            currentRevision = await _policyStore.GetPolicyRevisionAsync(
                plan.ApplicationDbId,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw AuthorizationException.ResourceIndeterminate(
                "Authorization policy revision could not be revalidated before computed data access.",
                exception);
        }

        if (currentRevision != plan.PolicyRevision)
        {
            throw QueryException.Forbidden(
                QueryErrorCodes.QueryFieldUsageForbidden,
                "Authorization policy changed before computed data access.");
        }
    }

    public static IReadOnlyDictionary<string, JsonElement?> EvaluateRow(
        QueryResultRow row,
        ComputedFieldDisplayPlan plan)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(plan);

        var result = new Dictionary<string, JsonElement?>(StringComparer.Ordinal);
        foreach (var (fieldId, authorized) in plan.RequestedFields)
        {
            ExpressionValue value;
            if (authorized.Masked)
            {
                value = new ExpressionValue.NullValue();
            }
            else
            {
                var values = new Dictionary<string, ExpressionValue>(StringComparer.Ordinal);
                foreach (var dependencyId in authorized.Definition.TopologicalOrder)
                {
                    if (plan.ComputedFields.TryGetValue(dependencyId, out var computedDependency))
                    {
                        if (!string.Equals(computedDependency.Mode, "display", StringComparison.Ordinal))
                            throw EvaluationFailed();

                        var context = new ExpressionEvaluationContext(
                            values,
                            EmptyInputs,
                            ComputationMode: ComputedFieldMode.Display);
                        try
                        {
                            values[dependencyId] = Evaluator.Evaluate(
                                computedDependency.Expression,
                                context,
                                plan.Functions,
                                EvaluationBudget);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            throw EvaluationFailed();
                        }
                    }
                    else
                    {
                        if (!plan.DependencyFields.TryGetValue(dependencyId, out var fieldDefinition))
                            throw SnapshotUnavailable();
                        row.Data.TryGetValue(dependencyId, out var rawValue);
                        values[dependencyId] = ToExpressionValue(rawValue, fieldDefinition);
                    }
                }

                if (!values.TryGetValue(fieldId, out var rootValue))
                    throw EvaluationFailed();
                value = rootValue;
                if (value is ExpressionValue.MissingValue)
                    value = new ExpressionValue.NullValue();
                else if (value is ExpressionValue.UnknownValue)
                    throw EvaluationFailed();
            }

            try
            {
                var computationResult = ComputedFieldV2ResultSerializer.CreateResult(
                    fieldId,
                    value,
                    computed: true,
                    masked: authorized.Masked,
                    definitionVersion: plan.DefinitionVersion,
                    engineSemanticVersion: plan.EngineSemanticVersion);
                result[fieldId] = JsonSerializer.SerializeToElement(computationResult).Clone();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw EvaluationFailed();
            }
        }

        return result;
    }

    private static ExpressionValue ToExpressionValue(JsonElement? raw, JsonElement fieldDefinition)
    {
        if (raw is null)
            return new ExpressionValue.MissingValue();

        var value = raw.Value;
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return new ExpressionValue.NullValue();

        if (!TryReadString(fieldDefinition, "type", out var type))
            return new ExpressionValue.UnknownValue();

        switch (type)
        {
            case "string":
                return value.ValueKind == JsonValueKind.String
                    ? new ExpressionValue.StringValue(value.GetString() ?? string.Empty)
                    : new ExpressionValue.UnknownValue();
            case "integer":
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var integer))
                    return new ExpressionValue.IntegerValue(integer);
                if (value.ValueKind == JsonValueKind.String
                    && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out integer))
                    return new ExpressionValue.IntegerValue(integer);
                return new ExpressionValue.UnknownValue();
            case "decimal":
                return TryDecimal(value, out var decimalValue)
                    ? new ExpressionValue.DecimalValue(decimalValue)
                    : new ExpressionValue.UnknownValue();
            case "boolean":
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? new ExpressionValue.BooleanValue(value.GetBoolean())
                    : new ExpressionValue.UnknownValue();
            case "date":
                return value.ValueKind == JsonValueKind.String
                    && DateOnly.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                        ? new ExpressionValue.DateValue(date)
                        : new ExpressionValue.UnknownValue();
            case "datetime":
                return value.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime)
                        ? new ExpressionValue.DateTimeValue(dateTime)
                        : new ExpressionValue.UnknownValue();
            case "uuid":
            case "reference":
                if (value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id))
                    return type == "uuid"
                        ? new ExpressionValue.UuidValue(id)
                        : new ExpressionValue.ReferenceValue(id);
                return new ExpressionValue.UnknownValue();
            case "enum":
                return value.ValueKind == JsonValueKind.String
                    ? new ExpressionValue.EnumValue(value.GetString() ?? string.Empty)
                    : new ExpressionValue.UnknownValue();
            case "money":
                if (value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("amount", out var amount)
                    && value.TryGetProperty("currency", out var currency)
                    && currency.ValueKind == JsonValueKind.String
                    && TryDecimal(amount, out var moneyAmount))
                    return new ExpressionValue.MoneyValue(moneyAmount, currency.GetString()!);
                return new ExpressionValue.UnknownValue();
            case "quantity":
                if (value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("value", out var quantityValue)
                    && value.TryGetProperty("unit", out var unit)
                    && unit.ValueKind == JsonValueKind.String
                    && TryDecimal(quantityValue, out var amountValue))
                    return new ExpressionValue.QuantityValue(amountValue, unit.GetString()!);
                return new ExpressionValue.UnknownValue();
            default:
                return new ExpressionValue.UnknownValue();
        }
    }

    private static bool TryDecimal(JsonElement value, out decimal result)
    {
        if (value.ValueKind == JsonValueKind.Number)
            return value.TryGetDecimal(out result);
        if (value.ValueKind == JsonValueKind.String)
            return decimal.TryParse(value.GetString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result);
        result = default;
        return false;
    }

    private static bool TryReadString(JsonElement element, string propertyName, out string value)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(property.GetString()))
        {
            value = property.GetString()!;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement array)
    {
        var result = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                throw SnapshotUnavailable();
            result.Add(item.GetString()!);
        }
        return result;
    }

    private static QueryException SnapshotUnavailable() =>
        QueryException.Unprocessable(
            QueryErrorCodes.QueryComputedFieldSnapshotUnavailable,
            "The exact published computed-field snapshot is unavailable or incompatible.");

    private static QueryException EvaluationFailed() =>
        QueryException.Unprocessable(
            QueryErrorCodes.QueryComputedFieldEvaluationFailed,
            "The computed display field could not be evaluated.");

    public sealed record ComputedFieldDisplayPlan(
        int DefinitionVersion,
        string EngineSemanticVersion,
        RecordScopeAst RecordScope,
        IReadOnlyDictionary<string, AuthorizedComputedField> RequestedFields,
        IReadOnlyDictionary<string, ComputedFieldRuntimeDefinition> ComputedFields,
        IReadOnlyDictionary<string, JsonElement> DependencyFields,
        IExpressionFunctionRegistry Functions,
        Guid ApplicationDbId = default,
        long PolicyRevision = 0);

    public sealed record AuthorizedComputedField(
        ComputedFieldRuntimeDefinition Definition,
        bool Masked);

    public sealed record ComputedFieldRuntimeDefinition(
        string FieldId,
        string Mode,
        ExpressionNode Expression,
        int ExpressionVersion,
        IReadOnlyList<string> TopologicalOrder);
}
