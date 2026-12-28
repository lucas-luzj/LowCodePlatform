using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.Domain.Filtering;

namespace LowCodePlatform.Query.UnitTests.Aggregation;

internal static class AggregateSqlTestData
{
    public static readonly Guid ApplicationDbId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid EntityDbId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");

    public static readonly PrincipalContext Principal = new(
        PrincipalId: Guid.Parse("99999999-0000-0000-0000-000000000001"),
        Username: "sales_a",
        DisplayName: "销售员A",
        ActiveDepartmentId: Guid.Parse("99999999-0000-0000-0000-000000000002"),
        RoleCodes: ["sales"],
        ManagedDepartmentIds: [],
        IsActive: true);

    public static IReadOnlyDictionary<string, QueryFieldMetadata> Fields()
    {
        var fields = new Dictionary<string, QueryFieldMetadata>(StringComparer.Ordinal)
        {
            ["id"] = new("id", "uuid", IsSystemField: true),
            ["created_by"] = new("created_by", "uuid", IsSystemField: true),
            ["created_at"] = new("created_at", "datetime", IsSystemField: true),
            ["modified_by"] = new("modified_by", "uuid", IsSystemField: true),
            ["modified_at"] = new("modified_at", "datetime", IsSystemField: true),
            ["owner_user_id"] = new("owner_user_id", "uuid", IsSystemField: true),
            ["owner_department_id"] = new("owner_department_id", "uuid", IsSystemField: true),
            ["version"] = new("version", "integer", IsSystemField: true),
            ["order_no"] = new("order_no", "string", IsSystemField: false),
            ["order_date"] = new("order_date", "date", IsSystemField: false),
            ["business_status"] = new("business_status", "enum", IsSystemField: false),
            ["total_amount"] = new("total_amount", "money", IsSystemField: false),
            ["total_amount_currency"] = new("total_amount_currency", "string", IsSystemField: false),
            ["item_amount"] = new("item_amount", "money", IsSystemField: false),
            ["item_amount_currency"] = new("item_amount_currency", "string", IsSystemField: false),
            ["quantity"] = new("quantity", "quantity", IsSystemField: false),
            ["discount"] = new("discount", "decimal", IsSystemField: false),
            ["stock_qty"] = new("stock_qty", "integer", IsSystemField: false)
        };

        return fields;
    }

    public static ValidatedQueryPlan Plan(
        IReadOnlyList<AggregateSpec>? aggregates = null,
        IReadOnlyList<string>? groupBy = null,
        FilterNode? filter = null,
        RecordScopeAst? scope = null,
        IReadOnlyDictionary<string, FieldPolicyRule>? policies = null,
        IReadOnlyDictionary<string, QueryFieldMetadata>? fields = null)
    {
        var group = groupBy ?? [];
        var aggs = aggregates ?? [];
        return new ValidatedQueryPlan(
            ApplicationDbId: ApplicationDbId,
            ApplicationCode: "sales_demo",
            EntityDbId: EntityDbId,
            EntityCode: "sales_order",
            IsAggregate: group.Count > 0 || aggs.Count > 0,
            Projection: [],
            Relationships: [],
            Filter: filter,
            GroupBy: group,
            Aggregates: aggs,
            Sort: [],
            PaginationMode: QueryContractConstants.PaginationOffset,
            Page: 1,
            PageSize: QueryContractConstants.DefaultPageSize,
            Cursor: null,
            Principal: Principal,
            RecordScope: scope ?? RecordScopeAst.All(),
            FieldPolicies: policies ?? new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            Fields: fields ?? Fields());
    }

    public static FilterNode Filter(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new FilterAstParser().Parse(document.RootElement);
    }
}

internal sealed class FakeRecordScopeSqlCompiler : IRecordScopeSqlCompiler
{
    public int CallCount { get; private set; }

    public string? LastTableAlias { get; private set; }

    public RecordScopeAst? LastScope { get; private set; }

    public PrincipalContext? LastPrincipal { get; private set; }

    public SqlFragment Compile(
        string tableAlias,
        RecordScopeAst scope,
        PrincipalContext principal,
        ref int parameterIndex)
    {
        CallCount++;
        LastTableAlias = tableAlias;
        LastScope = scope;
        LastPrincipal = principal;

        if (string.Equals(scope.Kind, RecordScopeAst.KindNone, StringComparison.Ordinal))
        {
            return new SqlFragment("FALSE", []);
        }

        if (string.Equals(scope.Kind, RecordScopeAst.KindCreatedBySelf, StringComparison.Ordinal))
        {
            parameterIndex++;
            var name = $"p{parameterIndex}";
            return new SqlFragment(
                $"{tableAlias}.created_by = @{name}",
                [new CompiledSqlParameter(name, principal.PrincipalId, "uuid")]);
        }

        if (string.Equals(scope.Kind, RecordScopeAst.KindCurrentDepartment, StringComparison.Ordinal))
        {
            if (principal.ActiveDepartmentId is null)
            {
                return new SqlFragment("FALSE", []);
            }

            parameterIndex++;
            var name = $"p{parameterIndex}";
            return new SqlFragment(
                $"{tableAlias}.owner_department_id = @{name}",
                [new CompiledSqlParameter(name, principal.ActiveDepartmentId.Value, "uuid")]);
        }

        return new SqlFragment("TRUE", []);
    }
}
