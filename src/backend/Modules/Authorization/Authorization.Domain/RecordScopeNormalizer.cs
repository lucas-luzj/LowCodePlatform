using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Domain;

/// <summary>
/// Validates and normalizes <see cref="RecordScopeAst"/> trees before they are stored,
/// merged or compiled. Invalid policy ASTs fail closed with
/// <see cref="AuthorizationException.PolicyInvalid"/>.
/// </summary>
public static class RecordScopeNormalizer
{
    private static readonly HashSet<string> LeafKinds = new(StringComparer.Ordinal)
    {
        RecordScopeAst.KindAll,
        RecordScopeAst.KindNone,
        RecordScopeAst.KindCreatedBySelf,
        RecordScopeAst.KindOwnedBySelf,
        RecordScopeAst.KindCurrentDepartment,
        RecordScopeAst.KindSpecificDepartments,
        RecordScopeAst.KindManagedDepartments
    };

    /// <summary>
    /// Validates the supplied AST and returns a normalized, deduplicated and simplified copy.
    /// </summary>
    /// <exception cref="AuthorizationException">Thrown with <see cref="AuthorizationErrorCodes.PolicyInvalid"/> when the AST is malformed.</exception>
    public static RecordScopeAst Normalize(RecordScopeAst? scope)
    {
        if (scope is null)
        {
            throw AuthorizationException.PolicyInvalid("RecordScope is required.");
        }

        var kind = NormalizeKind(scope.Kind);

        if (kind is RecordScopeAst.KindUnion or RecordScopeAst.KindIntersection)
        {
            if (scope.DepartmentIds is { Count: > 0 })
            {
                throw AuthorizationException.PolicyInvalid($"RecordScope '{kind}' must not declare department_ids.");
            }

            if (scope.Children is null || scope.Children.Count == 0)
            {
                throw AuthorizationException.PolicyInvalid($"RecordScope '{kind}' must contain at least one child.");
            }

            var children = new List<RecordScopeAst>(scope.Children.Count);
            foreach (var child in scope.Children)
            {
                if (child is null)
                {
                    throw AuthorizationException.PolicyInvalid($"RecordScope '{kind}' contains a null child.");
                }

                children.Add(Normalize(child));
            }

            return Simplify(kind, children);
        }

        if (!LeafKinds.Contains(kind))
        {
            throw AuthorizationException.PolicyInvalid($"Unknown RecordScope kind '{kind}'.");
        }

        if (scope.Children is { Count: > 0 })
        {
            throw AuthorizationException.PolicyInvalid($"RecordScope '{kind}' must not declare children.");
        }

        if (kind == RecordScopeAst.KindSpecificDepartments)
        {
            return RecordScopeAst.SpecificDepartments(Deduplicate(scope.DepartmentIds));
        }

        if (scope.DepartmentIds is { Count: > 0 })
        {
            throw AuthorizationException.PolicyInvalid($"RecordScope '{kind}' must not declare department_ids.");
        }

        return new RecordScopeAst(kind);
    }

    /// <summary>
    /// Normalizes every scope and merges them with a union. Returns <c>none</c> when the input is empty
    /// and simplifies to <c>all</c> when any scope is <c>all</c>.
    /// </summary>
    public static RecordScopeAst Union(IEnumerable<RecordScopeAst> scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);

        var normalized = scopes.Select(Normalize).ToList();
        return normalized.Count == 0 ? RecordScopeAst.None() : Simplify(RecordScopeAst.KindUnion, normalized);
    }

    /// <summary>
    /// Normalizes every scope and merges them with an intersection. Returns <c>all</c> when the input is empty
    /// and simplifies to <c>none</c> when any scope is <c>none</c>.
    /// </summary>
    public static RecordScopeAst Intersection(IEnumerable<RecordScopeAst> scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);

        var normalized = scopes.Select(Normalize).ToList();
        return normalized.Count == 0 ? RecordScopeAst.All() : Simplify(RecordScopeAst.KindIntersection, normalized);
    }

    private static string NormalizeKind(string? kind)
    {
        var normalized = kind?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized))
        {
            throw AuthorizationException.PolicyInvalid("RecordScope kind is required.");
        }

        return normalized;
    }

    private static IReadOnlyList<Guid> Deduplicate(IReadOnlyList<Guid>? departmentIds)
    {
        if (departmentIds is null || departmentIds.Count == 0)
        {
            return [];
        }

        var seen = new HashSet<Guid>();
        var result = new List<Guid>(departmentIds.Count);
        foreach (var departmentId in departmentIds)
        {
            if (seen.Add(departmentId))
            {
                result.Add(departmentId);
            }
        }

        return result;
    }

    private static RecordScopeAst Simplify(string kind, IReadOnlyList<RecordScopeAst> children)
    {
        if (kind == RecordScopeAst.KindUnion)
        {
            var flattened = new List<RecordScopeAst>();
            foreach (var child in children)
            {
                if (child.Kind == RecordScopeAst.KindAll)
                {
                    return RecordScopeAst.All();
                }

                if (child.Kind == RecordScopeAst.KindNone)
                {
                    continue;
                }

                if (child.Kind == RecordScopeAst.KindUnion && child.Children is { Count: > 0 })
                {
                    foreach (var grandChild in child.Children)
                    {
                        if (grandChild.Kind == RecordScopeAst.KindAll)
                        {
                            return RecordScopeAst.All();
                        }

                        if (grandChild.Kind != RecordScopeAst.KindNone)
                        {
                            flattened.Add(grandChild);
                        }
                    }

                    continue;
                }

                flattened.Add(child);
            }

            var distinct = DistinctByKey(flattened);
            return distinct.Count switch
            {
                0 => RecordScopeAst.None(),
                1 => distinct[0],
                _ => new RecordScopeAst(RecordScopeAst.KindUnion, Children: distinct)
            };
        }

        // intersection
        var intersectionChildren = new List<RecordScopeAst>();
        foreach (var child in children)
        {
            if (child.Kind == RecordScopeAst.KindNone)
            {
                return RecordScopeAst.None();
            }

            if (child.Kind == RecordScopeAst.KindAll)
            {
                continue;
            }

            if (child.Kind == RecordScopeAst.KindIntersection && child.Children is { Count: > 0 })
            {
                foreach (var grandChild in child.Children)
                {
                    if (grandChild.Kind == RecordScopeAst.KindNone)
                    {
                        return RecordScopeAst.None();
                    }

                    if (grandChild.Kind != RecordScopeAst.KindAll)
                    {
                        intersectionChildren.Add(grandChild);
                    }
                }

                continue;
            }

            intersectionChildren.Add(child);
        }

        var distinctIntersection = DistinctByKey(intersectionChildren);
        return distinctIntersection.Count switch
        {
            0 => RecordScopeAst.All(),
            1 => distinctIntersection[0],
            _ => new RecordScopeAst(RecordScopeAst.KindIntersection, Children: distinctIntersection)
        };
    }

    private static List<RecordScopeAst> DistinctByKey(IReadOnlyList<RecordScopeAst> nodes)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<RecordScopeAst>(nodes.Count);
        foreach (var node in nodes)
        {
            if (seen.Add(BuildKey(node)))
            {
                result.Add(node);
            }
        }

        return result;
    }

    private static string BuildKey(RecordScopeAst node)
    {
        if (node.Kind == RecordScopeAst.KindSpecificDepartments)
        {
            var ids = node.DepartmentIds ?? [];
            return $"{node.Kind}[{string.Join(',', ids.Select(static id => id.ToString("D")))}]";
        }

        if (node.Kind is RecordScopeAst.KindUnion or RecordScopeAst.KindIntersection)
        {
            var children = node.Children ?? [];
            return $"{node.Kind}({string.Join('|', children.Select(BuildKey))})";
        }

        return node.Kind;
    }
}
