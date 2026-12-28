using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.Domain.Filtering;

namespace LowCodePlatform.Query.UnitTests.Compilation;

internal static class CompilationTestData
{
    public static readonly Guid ApplicationDbId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid OrderEntityId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    public static readonly Guid CustomerEntityId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    public static readonly Guid ItemEntityId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000003");
    public static readonly Guid ProductEntityId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000004");
    public static readonly Guid TagEntityId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000005");
    public static readonly Guid RelationshipDbId = Guid.Parse("cccccccc-0000-0000-0000-000000000001");

    public static readonly PrincipalContext Principal = new(
        PrincipalId: Guid.Parse("99999999-0000-0000-0000-000000000001"),
        Username: "sales_a",
        DisplayName: "销售员A",
        ActiveDepartmentId: Guid.Parse("99999999-0000-0000-0000-000000000002"),
        RoleCodes: ["sales"],
        ManagedDepartmentIds: [Guid.Parse("99999999-0000-0000-0000-000000000003")],
        IsActive: true);

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static FilterNode ParseFilter(string json) => new FilterAstParser().Parse(Json(json));

    public static IReadOnlyDictionary<string, QueryFieldMetadata> BuildFields(
        params (string FieldId, string LogicalType)[] businessFields)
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
            ["version"] = new("version", "integer", IsSystemField: true)
        };

        foreach (var (fieldId, logicalType) in businessFields)
        {
            fields[fieldId] = new QueryFieldMetadata(fieldId, logicalType, IsSystemField: false);
        }

        foreach (var (fieldId, logicalType) in businessFields)
        {
            if (string.Equals(logicalType, "money", StringComparison.Ordinal))
            {
                fields[fieldId + "_currency"] = new QueryFieldMetadata(fieldId + "_currency", "string", IsSystemField: false);
            }
        }

        return fields;
    }

    public static IReadOnlyDictionary<string, QueryFieldMetadata> OrderFields() => BuildFields(
        ("order_no", "string"),
        ("customer_id", "reference"),
        ("order_date", "date"),
        ("business_status", "enum"),
        ("total_amount", "money"),
        ("quantity", "quantity"),
        ("discount", "decimal"),
        ("stock_qty", "integer"),
        ("is_vip", "boolean"),
        ("confirmed_at", "datetime"));

    public static IReadOnlyDictionary<string, QueryFieldMetadata> CustomerFields() => BuildFields(
        ("customer_code", "string"),
        ("name", "string"),
        ("credit_limit", "money"));

    public static IReadOnlyDictionary<string, QueryFieldMetadata> ItemFields() => BuildFields(
        ("sales_order_id", "reference"),
        ("product_id", "reference"),
        ("quantity", "quantity"),
        ("item_amount", "money"),
        ("discount", "decimal"));

    public static IReadOnlyDictionary<string, QueryFieldMetadata> ProductFields() => BuildFields(
        ("product_code", "string"),
        ("name", "string"),
        ("default_price", "money"),
        ("stock_qty", "integer"));

    public static IReadOnlyDictionary<string, QueryFieldMetadata> TagFields() => BuildFields(
        ("tag_name", "string"));

    public static ValidatedQueryPlan Plan(
        IReadOnlyList<QueryProjectionItem>? projection = null,
        IReadOnlyList<QueryRelationshipPlan>? relationships = null,
        FilterNode? filter = null,
        IReadOnlyList<SortSpec>? sort = null,
        string paginationMode = "offset",
        int page = 1,
        int pageSize = 20,
        string? cursor = null,
        RecordScopeAst? recordScope = null,
        PrincipalContext? principal = null,
        IReadOnlyDictionary<string, QueryFieldMetadata>? fields = null,
        bool isAggregate = false,
        int entityDefinitionVersion = 1) =>
        new(
            ApplicationDbId: ApplicationDbId,
            ApplicationCode: "sales_demo",
            EntityDbId: OrderEntityId,
            EntityCode: "sales_order",
            IsAggregate: isAggregate,
            Projection: projection ?? [],
            Relationships: relationships ?? [],
            Filter: filter,
            GroupBy: [],
            Aggregates: [],
            Sort: sort ?? [],
            PaginationMode: paginationMode,
            Page: page,
            PageSize: pageSize,
            Cursor: cursor,
            Principal: principal ?? Principal,
            RecordScope: recordScope ?? RecordScopeAst.All(),
            FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            Fields: fields ?? OrderFields(),
            EntityDefinitionVersion: entityDefinitionVersion);

    public static QueryRelationshipPlan Relationship(
        string alias,
        string relationshipType,
        string mode,
        bool joinFromParentAsSource,
        string? targetFieldId,
        string sourceEntityCode,
        Guid sourceEntityDbId,
        string targetEntityCode,
        Guid targetEntityDbId,
        IReadOnlyDictionary<string, QueryFieldMetadata> targetFields,
        RecordScopeAst? scope = null,
        FilterNode? filter = null,
        IReadOnlyList<QueryProjectionItem>? projection = null,
        IReadOnlyList<QueryRelationshipPlan>? children = null) =>
        new(
            Alias: alias,
            RelationshipCode: "rel_" + alias,
            RelationshipDbId: RelationshipDbId,
            RelationshipType: relationshipType,
            Mode: mode,
            SourceEntityCode: sourceEntityCode,
            SourceEntityDbId: sourceEntityDbId,
            TargetEntityCode: targetEntityCode,
            TargetEntityDbId: targetEntityDbId,
            TargetFieldId: targetFieldId,
            JoinFromParentAsSource: joinFromParentAsSource,
            Projection: projection ?? [],
            Filter: filter,
            AuthorizedScope: scope ?? RecordScopeAst.All(),
            FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            TargetFields: targetFields,
            Children: children ?? []);

    /// <summary>
    /// Parent is sales_order (relationship target); related row is customer (relationship source)
    /// referenced by sales_order.customer_id. Project-mode many-to-one projection.
    /// </summary>
    public static QueryRelationshipPlan CustomerProjection(
        string alias = "customer",
        string? targetFieldId = "customer_id",
        RecordScopeAst? scope = null,
        FilterNode? filter = null,
        IReadOnlyList<QueryProjectionItem>? projection = null,
        IReadOnlyList<QueryRelationshipPlan>? children = null) =>
        Relationship(
            alias: alias,
            relationshipType: "one_to_many",
            mode: "project",
            joinFromParentAsSource: false,
            targetFieldId: targetFieldId,
            sourceEntityCode: "customer",
            sourceEntityDbId: CustomerEntityId,
            targetEntityCode: "sales_order",
            targetEntityDbId: OrderEntityId,
            targetFields: CustomerFields(),
            scope: scope,
            filter: filter,
            projection: projection,
            children: children);

    /// <summary>
    /// Parent is sales_order (relationship source); related rows are sales_order_item records
    /// whose sales_order_id points back at the parent. To-many, must use EXISTS.
    /// </summary>
    public static QueryRelationshipPlan ItemsExists(
        string alias = "items",
        string mode = "exists",
        RecordScopeAst? scope = null,
        FilterNode? filter = null,
        IReadOnlyList<QueryProjectionItem>? projection = null,
        IReadOnlyList<QueryRelationshipPlan>? children = null) =>
        Relationship(
            alias: alias,
            relationshipType: "one_to_many",
            mode: mode,
            joinFromParentAsSource: true,
            targetFieldId: "sales_order_id",
            sourceEntityCode: "sales_order",
            sourceEntityDbId: OrderEntityId,
            targetEntityCode: "sales_order_item",
            targetEntityDbId: ItemEntityId,
            targetFields: ItemFields(),
            scope: scope,
            filter: filter,
            projection: projection,
            children: children);

    /// <summary>
    /// Many-to-many exists from product (source) to tag (target) through record_relation.
    /// </summary>
    public static QueryRelationshipPlan ProductTagsExists(
        string alias = "tags",
        string mode = "exists",
        RecordScopeAst? scope = null,
        FilterNode? filter = null,
        IReadOnlyList<QueryProjectionItem>? projection = null,
        IReadOnlyList<QueryRelationshipPlan>? children = null) =>
        Relationship(
            alias: alias,
            relationshipType: "many_to_many",
            mode: mode,
            joinFromParentAsSource: true,
            targetFieldId: null,
            sourceEntityCode: "product",
            sourceEntityDbId: ProductEntityId,
            targetEntityCode: "tag",
            targetEntityDbId: TagEntityId,
            targetFields: TagFields(),
            scope: scope,
            filter: filter,
            projection: projection,
            children: children);

    public static QueryRelationshipPlan ProductExistsForItem(
        string alias = "product",
        RecordScopeAst? scope = null,
        FilterNode? filter = null,
        IReadOnlyList<QueryProjectionItem>? projection = null,
        IReadOnlyList<QueryRelationshipPlan>? children = null) =>
        Relationship(
            alias: alias,
            relationshipType: "one_to_many",
            mode: "project",
            joinFromParentAsSource: false,
            targetFieldId: "product_id",
            sourceEntityCode: "product",
            sourceEntityDbId: ProductEntityId,
            targetEntityCode: "sales_order_item",
            targetEntityDbId: ItemEntityId,
            targetFields: ProductFields(),
            scope: scope,
            filter: filter,
            projection: projection,
            children: children);

    public static CompiledSqlParameter Parameter(CompiledSqlCommand command, string sqlReference)
    {
        var name = sqlReference.StartsWith('@') ? sqlReference[1..] : sqlReference;
        return command.Parameters.Single(parameter => string.Equals(parameter.Name, name, StringComparison.Ordinal));
    }
}
