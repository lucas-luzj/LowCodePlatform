using System.Text.Json;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.BusinessData.UnitTests.Runtime;

internal static class RuntimeTestData
{
    public const string ApplicationCode = "sales_demo";
    public const string CustomerEntityCode = "customer";
    public const string ProductEntityCode = "product";
    public const string SalesOrderEntityCode = "sales_order";
    public const string SalesOrderItemEntityCode = "sales_order_item";

    public static readonly Guid ApplicationDbId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid CustomerEntityId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid ProductEntityId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid SalesOrderEntityId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid SalesOrderItemEntityId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid CustomerOrdersRelationshipId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    public static readonly Guid OrderItemsRelationshipId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    public static readonly Guid ItemProductRelationshipId = Guid.Parse("77777777-7777-7777-7777-777777777777");

    public static readonly Guid PrincipalId = Guid.Parse("99999999-0000-0000-0000-000000000001");
    public static readonly Guid DepartmentId = Guid.Parse("99999999-0000-0000-0000-000000000002");

    public static BusinessExecutionContext Context(
        Guid? principalId = null,
        Guid? departmentId = null,
        bool includeDepartment = true) =>
        new()
        {
            ExecutionId = Guid.Parse("99999999-0000-0000-0000-000000000010"),
            PrincipalId = principalId ?? PrincipalId,
            InitiatorId = principalId ?? PrincipalId,
            CurrentDepartmentId = includeDepartment ? departmentId ?? DepartmentId : null,
            Source = "unit-test",
            CorrelationId = "test-correlation",
            ApplicationReleaseId = "test-release"
        };

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static string CustomerJson(string code = "C0001", string name = "示例客户") =>
        $$"""{ "customer_code": "{{code}}", "name": "{{name}}" }""";

    public static string ProductJson(string code = "P0001", string name = "示例商品", string unit = "件", string price = "100.00") =>
        $$"""
        {
          "product_code": "{{code}}",
          "name": "{{name}}",
          "unit": "{{unit}}",
          "default_price": { "amount": "{{price}}", "currency": "CNY" }
        }
        """;

    public static string SalesOrderJson(
        Guid customerId,
        string orderNo = "SO-001",
        string totalAmount = "100.00",
        string businessStatus = "draft",
        string orderDate = "2026-12-27") =>
        $$"""
        {
          "order_no": "{{orderNo}}",
          "customer_id": "{{customerId:D}}",
          "order_date": "{{orderDate}}",
          "business_status": "{{businessStatus}}",
          "total_amount": { "amount": "{{totalAmount}}", "currency": "CNY" }
        }
        """;

    public static string SalesOrderItemJson(
        Guid productId,
        string quantity = "2",
        string unitPrice = "50.00",
        string discount = "1.0000",
        string itemAmount = "100.00") =>
        $$"""
        {
          "product_id": "{{productId:D}}",
          "quantity": { "value": "{{quantity}}", "unit": "件" },
          "unit_price": { "amount": "{{unitPrice}}", "currency": "CNY" },
          "discount": "{{discount}}",
          "item_amount": { "amount": "{{itemAmount}}", "currency": "CNY" }
        }
        """;

    public static ApplicationRecord Application(Guid applicationDbId, string applicationCode) =>
        new(
            Id: applicationDbId,
            ApplicationCode: applicationCode,
            DisplayName: applicationCode,
            Description: null,
            Status: "active",
            CreatedAt: DateTimeOffset.UnixEpoch,
            CreatedBy: null,
            ModifiedAt: DateTimeOffset.UnixEpoch,
            ModifiedBy: null);

    public static StoredDefinitionRecord EntityDefinition(
        Guid applicationDbId,
        string applicationCode,
        Guid entityDbId,
        string entityCode,
        string fieldsJson,
        int version = 1,
        string status = DefinitionLifecycleStatus.Published)
    {
        var contentJson = $$"""{ "fields": {{fieldsJson}} }""";
        var document = new DefinitionDocument
        {
            DefinitionId = entityCode,
            DefinitionType = DefinitionContractConstants.TypeEntity,
            SchemaVersion = DefinitionContractConstants.CurrentSchemaVersion,
            DefinitionVersion = version,
            ApplicationId = applicationCode,
            Name = entityCode,
            Content = Json(contentJson)
        };

        return new StoredDefinitionRecord(
            Id: entityDbId,
            ApplicationDbId: applicationDbId,
            ApplicationId: applicationCode,
            DefinitionId: entityCode,
            DefinitionType: DefinitionContractConstants.TypeEntity,
            Version: version,
            BaseVersion: version > 1 ? version - 1 : null,
            SchemaVersion: DefinitionContractConstants.CurrentSchemaVersion,
            Status: status,
            ContentHash: "sha256:" + new string('0', 64),
            Document: document,
            CreatedAt: DateTimeOffset.UnixEpoch,
            CreatedBy: null,
            ValidatedAt: null,
            PublishedAt: null);
    }

    public static StoredDefinitionRecord RelationshipDefinition(
        Guid applicationDbId,
        string applicationCode,
        Guid relationshipDbId,
        string relationshipCode,
        string relationshipType,
        string sourceEntityCode,
        string targetEntityCode,
        string? targetFieldId = null,
        string ownership = "independent",
        string deletePolicy = "restrict",
        int version = 1,
        string status = DefinitionLifecycleStatus.Published)
    {
        var mappingJson = string.Equals(relationshipType, "many_to_many", StringComparison.Ordinal)
            ? """{ "junction_entity_id": "junction", "source_field_id": "source_id", "target_field_id": "target_id" }"""
            : $$"""{ "source_key": "id", "target_field_id": "{{targetFieldId}}" }""";
        var contentJson = $$"""
            {
              "relationship_type": "{{relationshipType}}",
              "source": { "entity_id": "{{sourceEntityCode}}" },
              "target": { "entity_id": "{{targetEntityCode}}" },
              "mapping": {{mappingJson}},
              "ownership": "{{ownership}}",
              "lifecycle": { "delete_policy": "{{deletePolicy}}" }
            }
            """;
        var document = new DefinitionDocument
        {
            DefinitionId = relationshipCode,
            DefinitionType = DefinitionContractConstants.TypeRelationship,
            SchemaVersion = DefinitionContractConstants.CurrentSchemaVersion,
            DefinitionVersion = version,
            ApplicationId = applicationCode,
            Name = relationshipCode,
            Content = Json(contentJson)
        };

        return new StoredDefinitionRecord(
            Id: relationshipDbId,
            ApplicationDbId: applicationDbId,
            ApplicationId: applicationCode,
            DefinitionId: relationshipCode,
            DefinitionType: DefinitionContractConstants.TypeRelationship,
            Version: version,
            BaseVersion: version > 1 ? version - 1 : null,
            SchemaVersion: DefinitionContractConstants.CurrentSchemaVersion,
            Status: status,
            ContentHash: "sha256:" + new string('0', 64),
            Document: document,
            CreatedAt: DateTimeOffset.UnixEpoch,
            CreatedBy: null,
            ValidatedAt: null,
            PublishedAt: null);
    }

    public static BusinessRecordEntity Record(
        Guid applicationId,
        Guid entityId,
        Guid recordId,
        string dataJson,
        long version = 1,
        int definitionVersion = 1,
        int mappingVersion = 1,
        Guid? ownerUserId = null,
        Guid? ownerDepartmentId = null,
        Guid? createdBy = null,
        DateTimeOffset? createdAt = null,
        Guid? modifiedBy = null,
        DateTimeOffset? modifiedAt = null,
        DateTimeOffset? deletedAt = null,
        Guid? deletedBy = null)
    {
        var timestamp = createdAt ?? new DateTimeOffset(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);
        return new BusinessRecordEntity(
            Id: recordId,
            ApplicationId: applicationId,
            EntityId: entityId,
            DefinitionVersion: definitionVersion,
            MappingVersion: mappingVersion,
            OwnerDepartmentId: ownerDepartmentId ?? DepartmentId,
            OwnerUserId: ownerUserId ?? PrincipalId,
            CreatedBy: createdBy ?? PrincipalId,
            CreatedAt: timestamp,
            ModifiedBy: modifiedBy ?? PrincipalId,
            ModifiedAt: modifiedAt ?? timestamp,
            DeletedAt: deletedAt,
            DeletedBy: deletedBy,
            Version: version,
            Data: Json(dataJson));
    }

    public static CreateRecordCommand CreateCommand(
        string entityCode,
        string dataJson,
        IReadOnlyDictionary<string, IReadOnlyList<JsonElement>>? children = null,
        string applicationCode = ApplicationCode,
        IBusinessExecutionContext? context = null) =>
        new(applicationCode, entityCode, Json(dataJson), children, context ?? Context());

    public static GetRecordQuery GetQuery(
        string entityCode,
        Guid recordId,
        string applicationCode = ApplicationCode,
        IBusinessExecutionContext? context = null) =>
        new(applicationCode, entityCode, recordId, context ?? Context());

    public static UpdateRecordCommand UpdateCommand(
        string entityCode,
        Guid recordId,
        long expectedVersion,
        string dataJson,
        string applicationCode = ApplicationCode,
        IBusinessExecutionContext? context = null) =>
        new(applicationCode, entityCode, recordId, expectedVersion, Json(dataJson), context ?? Context());

    public static DeleteRecordCommand DeleteCommand(
        string entityCode,
        Guid recordId,
        long expectedVersion,
        string applicationCode = ApplicationCode,
        IBusinessExecutionContext? context = null) =>
        new(applicationCode, entityCode, recordId, expectedVersion, context ?? Context());
}
