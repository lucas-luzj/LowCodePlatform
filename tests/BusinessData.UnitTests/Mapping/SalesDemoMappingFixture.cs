using System.Text.Json;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.BusinessData.UnitTests.Mapping;

internal static class SalesDemoMappingFixture
{
    public const string ApplicationCode = "sales_demo";

    private static readonly IReadOnlyDictionary<string, string> EntityFiles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["customer"] = "customer.json",
        ["product"] = "product.json",
        ["sales_order"] = "sales-order.json",
        ["sales_order_item"] = "sales-order-item.json"
    };

    private static readonly IReadOnlyDictionary<string, Guid> EntityGuids = new Dictionary<string, Guid>(StringComparer.Ordinal)
    {
        ["customer"] = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        ["product"] = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        ["sales_order"] = Guid.Parse("33333333-3333-3333-3333-333333333333"),
        ["sales_order_item"] = Guid.Parse("44444444-4444-4444-4444-444444444444")
    };

    private static readonly IReadOnlyDictionary<string, Guid> RelationshipGuids = new Dictionary<string, Guid>(StringComparer.Ordinal)
    {
        ["customer_orders"] = Guid.Parse("55555555-5555-5555-5555-555555555555"),
        ["order_items"] = Guid.Parse("66666666-6666-6666-6666-666666666666"),
        ["item_product"] = Guid.Parse("77777777-7777-7777-7777-777777777777")
    };

    public static readonly Guid ApplicationDbId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    public static string RepoRoot { get; } = FindRepoRoot();

    public static IReadOnlyList<string> EntityCodes { get; } = ["customer", "product", "sales_order", "sales_order_item"];

    public static string EntityFilePath(string entityCode) =>
        Path.Combine(RepoRoot, "definitions", "applications", "sales-demo", "entities", EntityFiles[entityCode]);

    public static string StorageMappingSchemaPath =>
        Path.Combine(RepoRoot, "definitions", "schemas", "storage", "storage-mapping.schema.json");

    public static string LoadEntityJson(string entityCode) => File.ReadAllText(EntityFilePath(entityCode));

    public static DefinitionDocument ParseDocument(string json) =>
        JsonSerializer.Deserialize<DefinitionDocument>(json)
        ?? throw new InvalidOperationException("Definition JSON could not be deserialized.");

    public static StoredDefinitionRecord CreateRecord(
        string definitionId,
        string definitionType,
        string json,
        Guid id,
        int version = 1) =>
        new(
            Id: id,
            ApplicationDbId: ApplicationDbId,
            ApplicationId: ApplicationCode,
            DefinitionId: definitionId,
            DefinitionType: definitionType,
            Version: version,
            BaseVersion: null,
            SchemaVersion: DefinitionContractConstants.CurrentSchemaVersion,
            Status: "published",
            ContentHash: "sha256:" + new string('0', 64),
            Document: ParseDocument(json),
            CreatedAt: DateTimeOffset.UnixEpoch,
            CreatedBy: null,
            ValidatedAt: null,
            PublishedAt: null);

    public static StoredDefinitionRecord LoadEntity(string entityCode) =>
        CreateRecord(entityCode, DefinitionContractConstants.TypeEntity, LoadEntityJson(entityCode), EntityGuids[entityCode]);

    public static IReadOnlyList<StoredDefinitionRecord> LoadRelationships()
    {
        var directory = Path.Combine(RepoRoot, "definitions", "applications", "sales-demo", "relationships");
        var records = new List<StoredDefinitionRecord>();
        foreach (var (relationshipCode, id) in RelationshipGuids.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var file = Path.Combine(directory, relationshipCode.Replace('_', '-') + ".json");
            records.Add(CreateRecord(
                relationshipCode,
                DefinitionContractConstants.TypeRelationship,
                File.ReadAllText(file),
                id));
        }

        return records;
    }

    public static StorageMappingCompilationContext CreateContext(
        string entityCode,
        IReadOnlyList<StoredDefinitionRecord>? relationships = null,
        string? entityJsonOverride = null,
        IFieldTypeRegistry? fieldTypes = null,
        Guid? mappingId = null,
        int mappingVersion = 1) =>
        new(
            MappingId: mappingId ?? Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001"),
            MappingVersion: mappingVersion,
            ApplicationDbId: ApplicationDbId,
            EntityDbId: EntityGuids[entityCode],
            EntityDefinition: entityJsonOverride is null
                ? LoadEntity(entityCode)
                : CreateRecord(entityCode, DefinitionContractConstants.TypeEntity, entityJsonOverride, EntityGuids[entityCode]),
            Relationships: relationships ?? LoadRelationships(),
            FieldTypes: fieldTypes ?? DefaultFieldTypeRegistry.Create());

    public static StorageMappingCompilationContext CreateContextForEntityJson(
        string entityCode,
        string contentJson,
        IReadOnlyList<StoredDefinitionRecord>? relationships = null,
        IFieldTypeRegistry? fieldTypes = null)
    {
        var document = new DefinitionDocument
        {
            DefinitionId = entityCode,
            DefinitionType = DefinitionContractConstants.TypeEntity,
            SchemaVersion = DefinitionContractConstants.CurrentSchemaVersion,
            DefinitionVersion = 1,
            ApplicationId = ApplicationCode,
            Name = entityCode,
            Content = JsonDocument.Parse(contentJson).RootElement.Clone()
        };

        var record = new StoredDefinitionRecord(
            Id: EntityGuids.TryGetValue(entityCode, out var id) ? id : Guid.Parse("99999999-9999-9999-9999-999999999999"),
            ApplicationDbId: ApplicationDbId,
            ApplicationId: ApplicationCode,
            DefinitionId: entityCode,
            DefinitionType: DefinitionContractConstants.TypeEntity,
            Version: 1,
            BaseVersion: null,
            SchemaVersion: DefinitionContractConstants.CurrentSchemaVersion,
            Status: "published",
            ContentHash: "sha256:" + new string('0', 64),
            Document: document,
            CreatedAt: DateTimeOffset.UnixEpoch,
            CreatedBy: null,
            ValidatedAt: null,
            PublishedAt: null);

        return new StorageMappingCompilationContext(
            MappingId: Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001"),
            MappingVersion: 1,
            ApplicationDbId: ApplicationDbId,
            EntityDbId: record.Id,
            EntityDefinition: record,
            Relationships: relationships ?? [],
            FieldTypes: fieldTypes ?? DefaultFieldTypeRegistry.Create());
    }

    public static StorageMappingCompilationContext CreateContextForRelationshipJson(
        string entityCode,
        string relationshipCode,
        string relationshipContentJson)
    {
        var envelope = $$"""
            {
              "definition_id": "{{relationshipCode}}",
              "definition_type": "relationship",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "{{ApplicationCode}}",
              "name": "{{relationshipCode}}",
              "content": {{relationshipContentJson}}
            }
            """;
        var relationship = CreateRecord(
            relationshipCode,
            DefinitionContractConstants.TypeRelationship,
            envelope,
            Guid.Parse("cccccccc-0000-0000-0000-000000000001"));
        return CreateContextForEntityJson(entityCode, """{"fields":[]}""", [relationship]);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "global.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root (global.json) not found.");
    }
}
