using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.Validation;

internal static class ValidationTestSupport
{
    public static readonly IFieldTypeRegistry FieldTypes = DefaultFieldTypeRegistry.Create();

    public static DefinitionDocument Parse(string json)
    {
        var document = JsonSerializer.Deserialize<DefinitionDocument>(json);
        Assert.NotNull(document);
        return document;
    }

    public static DefinitionValidationContext Context(params DefinitionDocument[] definitions) =>
        new()
        {
            ApplicationId = "sales_demo",
            Definitions = definitions,
            FieldTypes = FieldTypes
        };

    public static DefinitionDocument ApplicationDefinition(
        string id = "sales_demo",
        string appId = "sales_demo",
        string entities = """["customer", "sales_order"]""",
        string relationships = """["customer_orders"]""",
        int version = 1) =>
        Parse($$"""
        {
          "definition_id": "{{id}}",
          "definition_type": "application",
          "schema_version": "1.0.0",
          "definition_version": {{version}},
          "application_id": "{{appId}}",
          "name": "{{id}}",
          "content": {
            "code": "{{id}}",
            "display_name": "{{id}}",
            "settings": {
              "default_currency": "CNY",
              "timezone": "Asia/Shanghai",
              "default_language": "zh-CN"
            },
            "definition_references": {
              "entities": {{entities}},
              "relationships": {{relationships}}
            }
          }
        }
        """);

    public static DefinitionDocument Entity(
        string id,
        string code,
        string fieldsJson,
        string appId = "sales_demo",
        int version = 1) =>
        Parse($$"""
        {
          "definition_id": "{{id}}",
          "definition_type": "entity",
          "schema_version": "1.0.0",
          "definition_version": {{version}},
          "application_id": "{{appId}}",
          "name": "{{id}}",
          "content": {
            "code": "{{code}}",
            "identity": { "strategy": "uuid" },
            "fields": {{fieldsJson}}
          }
        }
        """);

    public static string Field(string fieldId, string type, string? extraJson = null)
    {
        var extra = string.IsNullOrWhiteSpace(extraJson) ? string.Empty : ", " + extraJson;
        return $$"""{ "field_id": "{{fieldId}}", "name": "{{fieldId}}", "type": "{{type}}", "required": false{{extra}} }""";
    }

    public static string ReferenceField(string fieldId, string targetEntityId, string? extraJson = null)
    {
        var config = "\"type_config\": { \"target_entity_id\": \"" + targetEntityId + "\" }";
        var combined = string.IsNullOrWhiteSpace(extraJson) ? config : config + ", " + extraJson;
        return Field(fieldId, "reference", combined);
    }

    public static DefinitionDocument Relationship(
        string id,
        string relationshipType,
        string sourceEntityId,
        string targetEntityId,
        string mappingJson,
        string ownership = "independent",
        string? deletePolicy = "restrict",
        string appId = "sales_demo",
        int version = 1)
    {
        var lifecycle = deletePolicy is null
            ? string.Empty
            : $$"""
              ,
                  "lifecycle": { "delete_policy": "{{deletePolicy}}" }
              """;

        return Parse($$"""
        {
          "definition_id": "{{id}}",
          "definition_type": "relationship",
          "schema_version": "1.0.0",
          "definition_version": {{version}},
          "application_id": "{{appId}}",
          "name": "{{id}}",
          "content": {
            "relationship_type": "{{relationshipType}}",
            "source": { "entity_id": "{{sourceEntityId}}" },
            "target": { "entity_id": "{{targetEntityId}}" },
            "mapping": {{mappingJson}},
            "ownership": "{{ownership}}"{{lifecycle}}
          }
        }
        """);
    }

    public static DefinitionDocument ValidApplication() =>
        ApplicationDefinition();

    public static DefinitionDocument ValidCustomer() =>
        Entity("customer", "Customer", "[" + Field("customer_code", "string") + "]");

    public static DefinitionDocument ValidOrder() =>
        Entity("sales_order", "SalesOrder", "[" + ReferenceField("customer_id", "customer") + "]");

    public static DefinitionDocument ValidRelationship() =>
        Relationship(
            "customer_orders",
            "one_to_many",
            "customer",
            "sales_order",
            """{ "source_key": "id", "target_field_id": "customer_id" }""");

    public static DefinitionDocument[] ValidPackage() =>
    [
        ValidApplication(),
        ValidCustomer(),
        ValidOrder(),
        ValidRelationship()
    ];

    public static async Task<IReadOnlyList<Diagnostic>> ValidateAsync(
        IDefinitionValidator validator,
        params DefinitionDocument[] definitions) =>
        await validator.ValidateAsync(Context(definitions));

    public static Diagnostic SingleWithCode(IReadOnlyList<Diagnostic> diagnostics, string code)
    {
        var matches = diagnostics.Where(d => d.Code == code).ToList();
        Assert.Single(matches);
        return matches[0];
    }
}
