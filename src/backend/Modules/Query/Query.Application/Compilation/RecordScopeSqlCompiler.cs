using System.Globalization;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Compilation;

/// <summary>
/// Compiles a server-produced <see cref="RecordScopeAst"/> into a parameterized SQL boolean
/// expression. Every principal id, department id and department collection is emitted as a
/// bound parameter; no value from the scope AST or principal is ever concatenated into SQL.
/// Missing/empty scopes fail closed.
/// </summary>
public sealed class RecordScopeSqlCompiler : IRecordScopeSqlCompiler
{
    public SqlFragment Compile(
        string tableAlias,
        RecordScopeAst scope,
        PrincipalContext principal,
        ref int parameterIndex)
    {
        var alias = SqlIdentifiers.EnsureTableAlias(tableAlias, "record scope");
        if (principal is null)
        {
            throw new ArgumentNullException(nameof(principal));
        }

        if (parameterIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(parameterIndex));
        }

        var parameters = new List<CompiledSqlParameter>();
        var sql = CompileNode(alias, scope, principal, parameters, ref parameterIndex);
        return new SqlFragment(sql, parameters);
    }

    private static string CompileNode(
        string alias,
        RecordScopeAst? scope,
        PrincipalContext principal,
        List<CompiledSqlParameter> parameters,
        ref int parameterIndex)
    {
        if (scope is null)
        {
            // Fail closed: a missing scope never grants visibility.
            return "FALSE";
        }

        var kind = scope.Kind?.Trim().ToLowerInvariant();
        switch (kind)
        {
            case RecordScopeAst.KindAll:
                return "TRUE";

            case RecordScopeAst.KindNone:
                return "FALSE";

            case RecordScopeAst.KindCreatedBySelf:
            {
                var parameter = AddParameter(parameters, ref parameterIndex, principal.PrincipalId, SqlParameterHints.Uuid);
                return $"{alias}.created_by = {parameter}";
            }

            case RecordScopeAst.KindOwnedBySelf:
            {
                var parameter = AddParameter(parameters, ref parameterIndex, principal.PrincipalId, SqlParameterHints.Uuid);
                return $"{alias}.owner_user_id = {parameter}";
            }

            case RecordScopeAst.KindCurrentDepartment:
            {
                // Only the server-validated ActiveDepartmentId from PrincipalContext is trusted;
                // client-requested departments never reach this compiler without verification.
                if (principal.ActiveDepartmentId is not { } departmentId)
                {
                    // Fail closed: a principal without an active department sees no department-scoped rows.
                    return "FALSE";
                }

                var parameter = AddParameter(parameters, ref parameterIndex, departmentId, SqlParameterHints.Uuid);
                return $"{alias}.owner_department_id = {parameter}";
            }

            case RecordScopeAst.KindSpecificDepartments:
            {
                var departmentIds = Deduplicate(scope.DepartmentIds);
                if (departmentIds.Length == 0)
                {
                    return "FALSE";
                }

                var parameter = AddParameter(parameters, ref parameterIndex, departmentIds, SqlParameterHints.UuidArray);
                return $"{alias}.owner_department_id = ANY({parameter})";
            }

            case RecordScopeAst.KindManagedDepartments:
            {
                var departmentIds = Deduplicate(principal.ManagedDepartmentIds);
                if (departmentIds.Length == 0)
                {
                    return "FALSE";
                }

                var parameter = AddParameter(parameters, ref parameterIndex, departmentIds, SqlParameterHints.UuidArray);
                return $"{alias}.owner_department_id = ANY({parameter})";
            }

            case RecordScopeAst.KindUnion:
            {
                var children = scope.Children;
                if (children is null || children.Count == 0)
                {
                    return "FALSE";
                }

                var parts = new List<string>(children.Count);
                foreach (var child in children)
                {
                    parts.Add(CompileNode(alias, child, principal, parameters, ref parameterIndex));
                }

                return "(" + string.Join(" OR ", parts) + ")";
            }

            case RecordScopeAst.KindIntersection:
            {
                var children = scope.Children;
                if (children is null || children.Count == 0)
                {
                    return "TRUE";
                }

                var parts = new List<string>(children.Count);
                foreach (var child in children)
                {
                    parts.Add(CompileNode(alias, child, principal, parameters, ref parameterIndex));
                }

                return "(" + string.Join(" AND ", parts) + ")";
            }

            default:
                throw QueryException.Unprocessable(
                    QueryErrorCodes.QuerySchemaInvalid,
                    $"RecordScope kind '{scope.Kind}' is not supported.");
        }
    }

    private static Guid[] Deduplicate(IReadOnlyList<Guid>? departmentIds)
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

        return result.ToArray();
    }

    private static string AddParameter(
        List<CompiledSqlParameter> parameters,
        ref int parameterIndex,
        object? value,
        string dbTypeHint)
    {
        var name = "p" + parameterIndex.ToString(CultureInfo.InvariantCulture);
        parameters.Add(new CompiledSqlParameter(name, value, dbTypeHint));
        parameterIndex++;
        return "@" + name;
    }
}
