using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Application.Validation;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.BusinessData.UnitTests.Validation;

internal static class ValidationFixture
{
    public static BusinessValueValidator CreateValidator() => new(DefaultFieldTypeRegistry.Create());

    public static StoredDefinitionRecord Entity(string fieldsJson, string entityId = "test_entity")
    {
        var contentJson = $$"""{ "fields": {{fieldsJson}} }""";
        var document = new DefinitionDocument
        {
            DefinitionId = entityId,
            DefinitionType = DefinitionContractConstants.TypeEntity,
            SchemaVersion = DefinitionContractConstants.CurrentSchemaVersion,
            DefinitionVersion = 1,
            ApplicationId = "test_app",
            Name = entityId,
            Content = JsonDocument.Parse(contentJson).RootElement.Clone()
        };

        return new StoredDefinitionRecord(
            Id: Guid.Parse("11111111-1111-1111-1111-111111111111"),
            ApplicationDbId: Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"),
            ApplicationId: "test_app",
            DefinitionId: entityId,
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
    }

    public static StoredDefinitionRecord LoadSalesDemoEntity(string entityCode, string fileName)
    {
        var root = FindRepoRoot();
        var path = Path.Combine(root, "definitions", "applications", "sales-demo", "entities", fileName);
        var document = JsonSerializer.Deserialize<DefinitionDocument>(File.ReadAllText(path))
            ?? throw new InvalidOperationException($"Failed to load '{path}'.");

        return new StoredDefinitionRecord(
            Id: Guid.Parse("22222222-2222-2222-2222-222222222222"),
            ApplicationDbId: Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"),
            ApplicationId: "sales_demo",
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
    }

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static JsonElement WithProperty(JsonElement baseObject, string propertyName, string rawValueJson)
    {
        var node = JsonNode.Parse(baseObject.GetRawText())!.AsObject();
        node[propertyName] = JsonNode.Parse(rawValueJson);
        return JsonSerializer.SerializeToElement(node);
    }

    public static JsonElement WithoutProperty(JsonElement baseObject, string propertyName)
    {
        var node = JsonNode.Parse(baseObject.GetRawText())!.AsObject();
        node.Remove(propertyName);
        return JsonSerializer.SerializeToElement(node);
    }

    public static string? CodeFor(ValidationResult result, string fieldId) =>
        result.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Path == $"data.{fieldId}")?.Code;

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
