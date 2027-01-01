using System.Text.RegularExpressions;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Parsing;
using LowCodePlatform.Expressions.Engine.Traversal;

namespace LowCodePlatform.Expressions.Engine.Dependency;

/// <summary>Stable failure codes for REM-CF-004 dependency graph construction.</summary>
public static class ExpressionDependencyGraphErrorCodes
{
    public const string MissingReference = "COMPUTED_FIELD_DEPENDENCY_MISSING";
    public const string Cycle = "COMPUTED_FIELD_DEPENDENCY_CYCLE";
    public const string BudgetExceeded = "COMPUTED_FIELD_BUDGET_EXCEEDED";
    public const string UnsupportedMode = "COMPUTED_FIELD_UNSUPPORTED_MODE";
    public const string InvalidDefinition = "COMPUTED_FIELD_DEFINITION_INVALID";
}

/// <summary>Safe graph-build failure; Message never includes expression text or field values.</summary>
public sealed class ExpressionDependencyGraphException : Exception
{
    public ExpressionDependencyGraphException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>
/// Pure deterministic builder for the frozen REM-CF-004 dependency graph. It consumes published
/// AST definitions and a snapshot-only relationship resolver; it performs no I/O, authorization,
/// database access or record evaluation.
/// </summary>
public sealed class ExpressionDependencyGraphBuilder
{
    private const string SchemaVersion = "1.0.0";
    private const string DefaultEngineSemanticVersion = "2.0.0";
    private static readonly Regex FieldIdPattern = new(
        "^[a-z][a-z0-9_]{0,149}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public ExpressionDependencyGraph Build(
        string rootFieldId,
        IReadOnlyCollection<ExpressionDependencyDefinition> definitions,
        IReadOnlySet<string> knownFieldIds,
        IExpressionDependencyReferenceResolver referenceResolver,
        ExpressionDependencyBudget? budget = null,
        string engineSemanticVersion = DefaultEngineSemanticVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootFieldId);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(knownFieldIds);
        ArgumentNullException.ThrowIfNull(referenceResolver);
        budget ??= ExpressionDependencyBudget.ComputedFieldV2;

        ValidateBudget(budget);
        if (!IsVersion(engineSemanticVersion))
        {
            throw InvalidDefinition("Engine semantic version must be a stable semantic version.");
        }

        if (!FieldIdPattern.IsMatch(rootFieldId))
        {
            throw InvalidDefinition("Root field identifier is invalid.");
        }

        var allKnown = new HashSet<string>(knownFieldIds, StringComparer.Ordinal);
        var computed = new Dictionary<string, ExpressionDependencyDefinition>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            if (definition is null
                || !FieldIdPattern.IsMatch(definition.FieldId)
                || definition.Expression is null
                || definition.ExpressionVersion < 2
                || definition.Mode is not (ComputedFieldMode.Display or ComputedFieldMode.Business))
            {
                throw InvalidDefinition("A computed field definition is invalid or uses an unsupported mode.");
            }

            if (!allKnown.Contains(definition.FieldId))
            {
                throw MissingReference();
            }

            if (!computed.TryAdd(definition.FieldId, definition))
            {
                throw InvalidDefinition("Computed field identifiers must be unique.");
            }
        }

        if (!computed.ContainsKey(rootFieldId))
        {
            throw MissingReference();
        }

        var directDependencies = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        IReadOnlyList<string> GetDependencies(string fieldId)
        {
            if (directDependencies.TryGetValue(fieldId, out var cached))
            {
                return cached;
            }

            var definition = computed[fieldId];
            var dependencies = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                ExpressionNodeReferenceVisitor.Visit(
                    definition.Expression,
                    new ExpressionNodeTraversalBudget(
                        budget.MaxExpressionDepth,
                        budget.MaxExpressionNodes),
                    onField: field => dependencies.Add(field.FieldId),
                    onFieldPath: fieldPath =>
                    {
                        if (!referenceResolver.TryResolveFieldPath(
                                fieldPath.RelationshipPath,
                                fieldPath.FieldId,
                                out var dependencyFieldId))
                        {
                            throw MissingReference();
                        }

                        dependencies.Add(ValidateResolvedFieldId(dependencyFieldId));
                    },
                    onAggregate: aggregate =>
                    {
                        if (!referenceResolver.TryResolveAggregate(
                                aggregate.Function,
                                aggregate.RelationshipId,
                                aggregate.FieldId,
                                out var aggregateDependencies)
                            || aggregateDependencies is null)
                        {
                            throw MissingReference();
                        }

                        foreach (var dependencyFieldId in aggregateDependencies)
                        {
                            dependencies.Add(ValidateResolvedFieldId(dependencyFieldId));
                        }
                    });
            }
            catch (ExpressionParseException exception)
                when (exception.Code == ExpressionParseDiagnosticCodes.BudgetExceeded)
            {
                throw BudgetExceeded();
            }

            var ordered = dependencies.OrderBy(static id => id, StringComparer.Ordinal).ToArray();
            if (ordered.Length > budget.MaxFanout)
            {
                throw BudgetExceeded();
            }

            foreach (var dependency in ordered)
            {
                if (!FieldIdPattern.IsMatch(dependency) || !allKnown.Contains(dependency))
                {
                    throw MissingReference();
                }
            }

            directDependencies[fieldId] = Array.AsReadOnly(ordered);
            return directDependencies[fieldId];
        }

        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var topologicalOrder = new List<string>();
        var reachable = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string fieldId)
        {
            reachable.Add(fieldId);
            if (reachable.Count > budget.MaxDependencyNodes)
            {
                throw BudgetExceeded();
            }

            if (!computed.ContainsKey(fieldId))
            {
                if (!visited.Contains(fieldId))
                {
                    visited.Add(fieldId);
                    topologicalOrder.Add(fieldId);
                }

                return;
            }

            if (visiting.Contains(fieldId))
            {
                throw new ExpressionDependencyGraphException(
                    ExpressionDependencyGraphErrorCodes.Cycle,
                    "Computed field dependency graph contains a cycle.");
            }

            if (visited.Contains(fieldId))
            {
                return;
            }

            visiting.Add(fieldId);
            foreach (var dependency in GetDependencies(fieldId))
            {
                Visit(dependency);
            }

            visiting.Remove(fieldId);
            visited.Add(fieldId);
            topologicalOrder.Add(fieldId);
        }

        Visit(rootFieldId);

        var longestDepth = new Dictionary<string, int>(StringComparer.Ordinal);
        int ComputeDepth(string fieldId)
        {
            if (!computed.ContainsKey(fieldId))
            {
                return 0;
            }

            if (longestDepth.TryGetValue(fieldId, out var existing))
            {
                return existing;
            }

            var depth = 1;
            foreach (var dependency in GetDependencies(fieldId))
            {
                if (computed.ContainsKey(dependency))
                {
                    depth = Math.Max(depth, checked(ComputeDepth(dependency) + 1));
                }
            }

            longestDepth[fieldId] = depth;
            if (depth > budget.MaxDependencyDepth)
            {
                throw BudgetExceeded();
            }

            return depth;
        }

        ComputeDepth(rootFieldId);

        var nodes = reachable
            .Where(computed.ContainsKey)
            .OrderBy(static id => id, StringComparer.Ordinal)
            .Select(fieldId =>
            {
                var definition = computed[fieldId];
                return new ExpressionDependencyGraphNode(
                    fieldId,
                    definition.Mode,
                    GetDependencies(fieldId),
                    definition.ExpressionVersion);
            })
            .ToArray();

        return new ExpressionDependencyGraph(
            SchemaVersion,
            rootFieldId,
            Array.AsReadOnly(nodes),
            budget,
            Acyclic: true,
            Array.AsReadOnly(topologicalOrder.ToArray()),
            engineSemanticVersion);
    }

    private static string ValidateResolvedFieldId(string fieldId)
    {
        if (!FieldIdPattern.IsMatch(fieldId))
        {
            throw MissingReference();
        }

        return fieldId;
    }

    private static void ValidateBudget(ExpressionDependencyBudget budget)
    {
        if (budget.MaxDependencyDepth is < 1 or > 8
            || budget.MaxDependencyNodes is < 1 or > 64
            || budget.MaxFanout is < 1 or > 32
            || budget.MaxExpressionDepth is < 1 or > 16
            || budget.MaxExpressionNodes is < 1 or > 128)
        {
            throw BudgetExceeded();
        }
    }

    private static bool IsVersion(string value) =>
        Regex.IsMatch(value, "^[0-9]+\\.[0-9]+\\.[0-9]+$", RegexOptions.CultureInvariant);

    private static ExpressionDependencyGraphException MissingReference() =>
        new(
            ExpressionDependencyGraphErrorCodes.MissingReference,
            "Computed field dependency could not be resolved in the published definition snapshot.");

    private static ExpressionDependencyGraphException BudgetExceeded() =>
        new(
            ExpressionDependencyGraphErrorCodes.BudgetExceeded,
            "Computed field dependency graph exceeded a frozen resource budget.");

    private static ExpressionDependencyGraphException InvalidDefinition(string message) =>
        new(ExpressionDependencyGraphErrorCodes.InvalidDefinition, message);
}
