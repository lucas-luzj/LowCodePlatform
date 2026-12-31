using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Query.Application.Validation;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.UnitTests.Validation;

internal static class QueryValidationTestData
{
    public const string ApplicationCode = "sales_demo";
    public const string SalesOrder = "sales_order";
    public const string Customer = "customer";
    public const string SalesOrderItem = "sales_order_item";
    public const string Product = "product";
    public const string Tag = "tag";

    public static readonly Guid ApplicationDbId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid MatchedPolicyId = Guid.Parse("88888888-8888-8888-8888-888888888888");

    public static readonly PrincipalContext Principal = new(
        PrincipalId: Guid.Parse("99999999-0000-0000-0000-000000000001"),
        Username: "sales_a",
        DisplayName: "销售员A",
        ActiveDepartmentId: Guid.Parse("99999999-0000-0000-0000-000000000002"),
        RoleCodes: ["sales"],
        ManagedDepartmentIds: [],
        IsActive: true);

    public const string SalesOrderFields = """
        [
          { "field_id": "order_no", "type": "string" },
          { "field_id": "customer_id", "type": "reference", "type_config": { "target_entity_id": "customer" } },
          { "field_id": "order_date", "type": "date" },
          { "field_id": "business_status", "type": "enum" },
          { "field_id": "total_amount", "type": "money", "type_config": { "currency": "CNY", "precision": 18, "scale": 2 } }
        ]
        """;

    public const string CustomerFields = """
        [
          { "field_id": "customer_code", "type": "string" },
          { "field_id": "name", "type": "string" },
          { "field_id": "credit_limit", "type": "money", "type_config": { "currency": "CNY", "precision": 18, "scale": 2 } }
        ]
        """;

    public const string SalesOrderItemFields = """
        [
          { "field_id": "sales_order_id", "type": "reference", "type_config": { "target_entity_id": "sales_order" } },
          { "field_id": "product_id", "type": "reference", "type_config": { "target_entity_id": "product" } },
          { "field_id": "quantity", "type": "quantity" },
          { "field_id": "unit_price", "type": "money" },
          { "field_id": "item_amount", "type": "money" },
          { "field_id": "discount", "type": "decimal" }
        ]
        """;

    public const string ProductFields = """
        [
          { "field_id": "product_code", "type": "string" },
          { "field_id": "name", "type": "string" },
          { "field_id": "default_price", "type": "money" },
          { "field_id": "stock_qty", "type": "integer" }
        ]
        """;

    public const string TagFields = """
        [
          { "field_id": "tag_name", "type": "string" }
        ]
        """;

    public const string NodeFields = """
        [
          { "field_id": "label", "type": "string" }
        ]
        """;

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static QueryRequest Query(
        string entityId,
        IReadOnlyList<QueryProjectionItem>? projection = null,
        IReadOnlyList<QueryRelationshipSpec>? relationships = null,
        JsonElement? filter = null,
        IReadOnlyList<string>? groupBy = null,
        IReadOnlyList<AggregateSpec>? aggregates = null,
        IReadOnlyList<SortSpec>? sort = null,
        PaginationSpec? pagination = null) =>
        new(
            QueryId: null,
            QueryVersion: null,
            Source: new QuerySource(entityId),
            Projection: projection,
            Relationships: relationships,
            Filter: filter,
            GroupBy: groupBy,
            Aggregates: aggregates,
            Sort: sort,
            Pagination: pagination);

    public static ResolvedEntityDefinition Entity(
        string entityCode,
        string fieldsJson,
        string status = DefinitionLifecycleStatus.Published,
        Guid? dbId = null)
    {
        var id = dbId ?? Guid.NewGuid();
        var content = Json($$"""{ "fields": {{fieldsJson}} }""");
        var document = new DefinitionDocument
        {
            DefinitionId = entityCode,
            DefinitionType = DefinitionContractConstants.TypeEntity,
            SchemaVersion = DefinitionContractConstants.CurrentSchemaVersion,
            DefinitionVersion = 1,
            ApplicationId = ApplicationCode,
            Name = entityCode,
            Content = content
        };
        var record = new StoredDefinitionRecord(
            Id: id,
            ApplicationDbId: ApplicationDbId,
            ApplicationId: ApplicationCode,
            DefinitionId: entityCode,
            DefinitionType: DefinitionContractConstants.TypeEntity,
            Version: 1,
            BaseVersion: null,
            SchemaVersion: DefinitionContractConstants.CurrentSchemaVersion,
            Status: status,
            ContentHash: "sha256:" + new string('0', 64),
            Document: document,
            CreatedAt: DateTimeOffset.UnixEpoch,
            CreatedBy: null,
            ValidatedAt: null,
            PublishedAt: null);

        return new ResolvedEntityDefinition(
            ApplicationDbId: ApplicationDbId,
            ApplicationCode: ApplicationCode,
            EntityDbId: id,
            EntityCode: entityCode,
            DefinitionVersion: 1,
            Status: status,
            EntityRecord: record,
            Relationships: []);
    }

    public static ResolvedRelationshipDefinition Relationship(
        string relationshipCode,
        string relationshipType,
        string sourceEntityCode,
        string targetEntityCode,
        string? targetFieldId = null,
        string status = DefinitionLifecycleStatus.Published)
    {
        var id = Guid.NewGuid();
        var content = JsonSerializer.SerializeToElement(new
        {
            relationship_type = relationshipType,
            source = new { entity_id = sourceEntityCode },
            target = new { entity_id = targetEntityCode },
            mapping = new { target_field_id = targetFieldId }
        });
        var document = new DefinitionDocument
        {
            DefinitionId = relationshipCode,
            DefinitionType = DefinitionContractConstants.TypeRelationship,
            SchemaVersion = DefinitionContractConstants.CurrentSchemaVersion,
            DefinitionVersion = 1,
            ApplicationId = ApplicationCode,
            Name = relationshipCode,
            Content = content
        };
        var record = new StoredDefinitionRecord(
            Id: id,
            ApplicationDbId: ApplicationDbId,
            ApplicationId: ApplicationCode,
            DefinitionId: relationshipCode,
            DefinitionType: DefinitionContractConstants.TypeRelationship,
            Version: 1,
            BaseVersion: null,
            SchemaVersion: DefinitionContractConstants.CurrentSchemaVersion,
            Status: status,
            ContentHash: "sha256:" + new string('0', 64),
            Document: document,
            CreatedAt: DateTimeOffset.UnixEpoch,
            CreatedBy: null,
            ValidatedAt: null,
            PublishedAt: null);

        return new ResolvedRelationshipDefinition(
            ApplicationDbId: ApplicationDbId,
            ApplicationCode: ApplicationCode,
            RelationshipDbId: id,
            RelationshipCode: relationshipCode,
            DefinitionVersion: 1,
            Status: status,
            RelationshipType: relationshipType,
            SourceEntityCode: sourceEntityCode,
            SourceEntityDbId: Guid.NewGuid(),
            TargetEntityCode: targetEntityCode,
            TargetEntityDbId: Guid.NewGuid(),
            TargetFieldId: targetFieldId,
            Ownership: "independent",
            DeletePolicy: "restrict",
            RelationshipRecord: record);
    }

    public static string AndConditions(int count, string conditionJson = """{ "field_id": "order_no", "operator": "eq", "value": "SO-1" }""")
        => "{\"operator\":\"and\",\"conditions\":[" + string.Join(",", Enumerable.Repeat(conditionJson, count)) + "]}";

    public static string NestedGroups(int groupDepth, string leafJson)
    {
        var open = string.Concat(Enumerable.Repeat("{\"operator\":\"and\",\"conditions\":[", groupDepth));
        var close = string.Concat(Enumerable.Repeat("]}", groupDepth));
        return open + leafJson + close;
    }
}

internal sealed class FakeRecordIdentityResolver : IRecordIdentityResolver
{
    private readonly Dictionary<string, ResolvedEntityDefinition> _entities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ResolvedRelationshipDefinition> _relationships = new(StringComparer.Ordinal);

    public void AddEntity(ResolvedEntityDefinition entity) => _entities[entity.EntityCode] = entity;

    public void AddRelationship(ResolvedRelationshipDefinition relationship) =>
        _relationships[relationship.RelationshipCode] = relationship;

    public Task<ResolvedEntityDefinition> ResolvePublishedEntityAsync(
        string applicationCode,
        string entityCode,
        int? version = null,
        CancellationToken cancellationToken = default)
    {
        if (!_entities.TryGetValue(entityCode, out var entity))
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.EntityDefinitionNotFound,
                $"Entity '{entityCode}' was not found.");
        }

        if (!string.Equals(entity.Status, DefinitionLifecycleStatus.Published, StringComparison.Ordinal))
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.EntityDefinitionNotPublished,
                $"Entity '{entityCode}' is not published.");
        }

        return Task.FromResult(entity);
    }

    public Task<ResolvedRelationshipDefinition> ResolvePublishedRelationshipAsync(
        string applicationCode,
        string relationshipCode,
        CancellationToken cancellationToken = default)
    {
        if (!_relationships.TryGetValue(relationshipCode, out var relationship))
        {
            throw BusinessDataException.NotFound(
                BusinessDataErrorCodes.RelationshipNotFound,
                $"Relationship '{relationshipCode}' was not found.");
        }

        if (!string.Equals(relationship.Status, DefinitionLifecycleStatus.Published, StringComparison.Ordinal))
        {
            throw BusinessDataException.Unprocessable(
                BusinessDataErrorCodes.EntityDefinitionNotPublished,
                $"Relationship '{relationshipCode}' is not published.");
        }

        return Task.FromResult(relationship);
    }
}

internal sealed class FakeAuthorizationPdp : IAuthorizationPdp
{
    public List<AuthorizationRequest> Requests { get; } = [];

    public Func<AuthorizationRequest, AuthorizationDecision> Handler { get; set; } = request => Permit(request);

    public Task<AuthorizationDecision> EvaluateAsync(
        AuthorizationRequest request,
        CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return Task.FromResult(Handler(request));
    }

    public static AuthorizationDecision Permit(
        AuthorizationRequest request,
        RecordScopeAst? scope = null,
        IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies = null,
        bool allowAggregate = true) =>
        new(
            AuthorizationDecisionType.Permit,
            scope ?? RecordScopeAst.All(),
            fieldPolicies ?? new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            allowAggregate,
            ["AUTH_PERMIT"],
            [QueryValidationTestData.MatchedPolicyId]);
}

internal sealed class FakeApplicationAccessEvaluator : IApplicationAccessEvaluator
{
    public ApplicationAccessDecision Decision { get; set; } = ApplicationAccessDecision.Permit();

    public Task<ApplicationAccessDecision> EvaluateAsync(
        PrincipalContext principal,
        Guid applicationId,
        string applicationCode,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Decision);
}

internal sealed class FakeApplicationRepository : IApplicationRepository
{
    private readonly ApplicationRecord _application = new(
        Id: QueryValidationTestData.ApplicationDbId,
        ApplicationCode: QueryValidationTestData.ApplicationCode,
        DisplayName: QueryValidationTestData.ApplicationCode,
        Description: null,
        Status: "active",
        CreatedAt: DateTimeOffset.UnixEpoch,
        CreatedBy: null,
        ModifiedAt: DateTimeOffset.UnixEpoch,
        ModifiedBy: null);

    public Task<ApplicationRecord?> GetByCodeAsync(string applicationCode, CancellationToken cancellationToken = default) =>
        Task.FromResult<ApplicationRecord?>(string.Equals(applicationCode, _application.ApplicationCode, StringComparison.Ordinal) ? _application : null);

    public Task<ApplicationRecord?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult<ApplicationRecord?>(id == _application.Id ? _application : null);

    public Task<IReadOnlyList<ApplicationRecord>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ApplicationRecord>>([_application]);

    public Task<ApplicationRecord> CreateAsync(string applicationCode, string displayName, string? description, Guid? createdBy, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<ApplicationRecord?> UpdateAsync(string applicationCode, string displayName, string? description, string? status, Guid? modifiedBy, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class QueryValidationFixture
{
    public QueryValidationFixture()
    {
        Resolver.AddEntity(QueryValidationTestData.Entity(QueryValidationTestData.SalesOrder, QueryValidationTestData.SalesOrderFields));
        Resolver.AddEntity(QueryValidationTestData.Entity(QueryValidationTestData.Customer, QueryValidationTestData.CustomerFields));
        Resolver.AddEntity(QueryValidationTestData.Entity(QueryValidationTestData.SalesOrderItem, QueryValidationTestData.SalesOrderItemFields));
        Resolver.AddEntity(QueryValidationTestData.Entity(QueryValidationTestData.Product, QueryValidationTestData.ProductFields));
        Resolver.AddEntity(QueryValidationTestData.Entity(QueryValidationTestData.Tag, QueryValidationTestData.TagFields));
        Resolver.AddEntity(QueryValidationTestData.Entity("node_a", QueryValidationTestData.NodeFields));
        Resolver.AddEntity(QueryValidationTestData.Entity("node_b", QueryValidationTestData.NodeFields));
        Resolver.AddEntity(QueryValidationTestData.Entity("node_c", QueryValidationTestData.NodeFields));
        Resolver.AddEntity(QueryValidationTestData.Entity("node_d", QueryValidationTestData.NodeFields));

        Resolver.AddRelationship(QueryValidationTestData.Relationship(
            "order_customer", "many_to_one", QueryValidationTestData.SalesOrder, QueryValidationTestData.Customer, "customer_id"));
        Resolver.AddRelationship(QueryValidationTestData.Relationship(
            "order_items", "one_to_many", QueryValidationTestData.SalesOrder, QueryValidationTestData.SalesOrderItem, "sales_order_id"));
        Resolver.AddRelationship(QueryValidationTestData.Relationship(
            "item_product", "many_to_one", QueryValidationTestData.SalesOrderItem, QueryValidationTestData.Product, "product_id"));
        Resolver.AddRelationship(QueryValidationTestData.Relationship(
            "customer_orders", "one_to_many", QueryValidationTestData.Customer, QueryValidationTestData.SalesOrder, "customer_id"));
        Resolver.AddRelationship(QueryValidationTestData.Relationship(
            "product_tags", "many_to_many", QueryValidationTestData.Product, QueryValidationTestData.Tag, "tag_id"));
        Resolver.AddRelationship(QueryValidationTestData.Relationship("a_b", "one_to_one", "node_a", "node_b"));
        Resolver.AddRelationship(QueryValidationTestData.Relationship("b_c", "one_to_one", "node_b", "node_c"));
        Resolver.AddRelationship(QueryValidationTestData.Relationship("c_d", "one_to_one", "node_c", "node_d"));

        Validator = new QueryValidator(Resolver, Pdp, ApplicationAccess, Applications);
    }

    public FakeRecordIdentityResolver Resolver { get; } = new();

    public FakeAuthorizationPdp Pdp { get; } = new();

    public FakeApplicationAccessEvaluator ApplicationAccess { get; } = new();

    public FakeApplicationRepository Applications { get; } = new();

    public QueryValidator Validator { get; }
}
