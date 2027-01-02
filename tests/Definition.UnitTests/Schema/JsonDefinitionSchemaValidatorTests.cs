using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Definition.Application.Schema;
using LowCodePlatform.Definition.Contracts;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.Schema;

public sealed class JsonDefinitionSchemaValidatorTests
{
    private const string ApplicationDefinitionJson = """
        {
          "definition_id": "crm_app",
          "definition_type": "application",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "crm_app",
          "name": "CRM",
          "content": {
            "code": "crm_app",
            "display_name": "CRM",
            "settings": {
              "default_currency": "CNY",
              "timezone": "Asia/Shanghai",
              "default_language": "zh-CN"
            },
            "definition_references": {
              "entities": ["customer"],
              "relationships": ["customer_orders"]
            }
          }
        }
        """;

    private const string EntityDefinitionJson = """
        {
          "definition_id": "customer",
          "definition_type": "entity",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "crm_app",
          "name": "Customer",
          "content": {
            "code": "Customer",
            "identity": { "strategy": "uuid" },
            "storage": { "strategy": "hybrid" },
            "fields": [
              {
                "field_id": "name",
                "name": "Name",
                "type": "string",
                "required": true,
                "constraints": { "min_length": 1, "max_length": 200 }
              },
              {
                "field_id": "credit_limit",
                "name": "Credit Limit",
                "type": "money",
                "required": false,
                "type_config": { "currency": "CNY", "precision": 18, "scale": 2, "rounding": "half_up" }
              },
              {
                "field_id": "stock_qty",
                "name": "Stock Qty",
                "type": "quantity",
                "required": false,
                "type_config": { "precision": 18, "scale": 4, "unit": "pcs" }
              },
              {
                "field_id": "owner_customer",
                "name": "Owner Customer",
                "type": "reference",
                "required": false,
                "type_config": { "target_entity_id": "customer" }
              },
              {
                "field_id": "status",
                "name": "Status",
                "type": "enum",
                "required": true,
                "type_config": { "values": ["active", "inactive"] }
              },
              {
                "field_id": "rate",
                "name": "Rate",
                "type": "decimal",
                "required": false,
                "type_config": { "precision": 10, "scale": 4 }
              }
            ],
            "system_fields": { "created_at": true, "version": true }
          }
        }
        """;

    private const string OneToManyRelationshipJson = """
        {
          "definition_id": "customer_orders",
          "definition_type": "relationship",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "crm_app",
          "name": "Customer Orders",
          "content": {
            "relationship_type": "one_to_many",
            "source": { "entity_id": "customer" },
            "target": { "entity_id": "order" },
            "mapping": { "source_key": "id", "target_field_id": "customer_id" },
            "ownership": "aggregate_child",
            "lifecycle": { "delete_policy": "cascade" }
          }
        }
        """;

    private const string ManyToManyRelationshipJson = """
        {
          "definition_id": "order_products",
          "definition_type": "relationship",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "crm_app",
          "name": "Order Products",
          "content": {
            "relationship_type": "many_to_many",
            "source": { "entity_id": "order" },
            "target": { "entity_id": "product" },
            "mapping": {
              "junction_entity_id": "order_item",
              "source_field_id": "order_id",
              "target_field_id": "product_id"
            },
            "ownership": "independent"
          }
        }
        """;

    private static readonly JsonDefinitionSchemaValidator Validator = JsonDefinitionSchemaValidator.CreateDefault();

    [Fact]
    public void Validate_ValidApplicationDefinition_Passes()
    {
        var result = Validator.Validate(ApplicationDefinitionJson);

        AssertValid(result);
    }

    [Fact]
    public void Validate_ValidApplicationDefinition_WithExpectedDefinitionType_Passes()
    {
        var result = Validator.Validate(ApplicationDefinitionJson, DefinitionContractConstants.TypeApplication);

        AssertValid(result);
    }

    [Fact]
    public void Validate_ValidEntityDefinitionWithEmbeddedFields_Passes()
    {
        var result = Validator.Validate(EntityDefinitionJson, DefinitionContractConstants.TypeEntity);

        AssertValid(result);
    }

    [Fact]
    public void Validate_ComputedEntitySchemaVersion1_1_Passes()
    {
        var repositoryRoot = JsonDefinitionSchemaValidator.FindRepositoryRoot();
        var samplePath = Path.Combine(
            repositoryRoot,
            "definitions",
            "schemas",
            "definition",
            "samples",
            "valid-computed-entity-1.1.0.json");
        var result = Validator.Validate(
            File.ReadAllText(samplePath),
            DefinitionContractConstants.TypeEntity);

        AssertValid(result);
    }

    [Fact]
    public void Validate_ComputedFieldMustBeReadonlyAndCannotDeclareDefault()
    {
        var repositoryRoot = JsonDefinitionSchemaValidator.FindRepositoryRoot();
        var samplePath = Path.Combine(
            repositoryRoot,
            "definitions",
            "schemas",
            "definition",
            "samples",
            "valid-computed-entity-1.1.0.json");
        var json = Mutate(File.ReadAllText(samplePath), root =>
        {
            root["content"]!["fields"]!.AsArray()[^1]!["readonly"] = false;
            root["content"]!["fields"]!.AsArray()[^1]!["default"] = true;
        });

        var result = Validator.Validate(json, DefinitionContractConstants.TypeEntity);

        Assert.False(result.Valid);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == DiagnosticCode.SchemaValidationFailed);
    }

    [Fact]
    public void Validate_ComputedFieldInFrozenEntitySchema1_0_IsRejected()
    {
        var json = Mutate(EntityDefinitionJson, root =>
        {
            root["content"]!["fields"]![0]!["computed"] = new JsonObject
            {
                ["schema_version"] = "1.0.0",
                ["field_id"] = "name",
                ["mode"] = "display",
                ["result_type"] = "string",
                ["expression"] = new JsonObject { ["kind"] = "literal", ["value"] = "x" },
                ["dependencies"] = new JsonArray(),
                ["expression_version"] = 2
            };
        });

        var result = Validator.Validate(json, DefinitionContractConstants.TypeEntity);

        Assert.False(result.Valid);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == DiagnosticCode.SchemaValidationFailed);
    }

    [Fact]
    public void Validate_ApplicationCannotUseEntitySchemaVersion1_1()
    {
        var json = Mutate(ApplicationDefinitionJson, root => root["schema_version"] = "1.1.0");

        var result = Validator.Validate(json, DefinitionContractConstants.TypeApplication);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaVersionUnsupported, diagnostic.Code);
    }

    [Fact]
    public void Validate_ValidRelationshipDefinition_OneToMany_Passes()
    {
        var result = Validator.Validate(OneToManyRelationshipJson, DefinitionContractConstants.TypeRelationship);

        AssertValid(result);
    }

    [Fact]
    public void Validate_ValidRelationshipDefinition_ManyToMany_Passes()
    {
        var result = Validator.Validate(ManyToManyRelationshipJson, DefinitionContractConstants.TypeRelationship);

        AssertValid(result);
    }

    [Fact]
    public void Validate_JsonElementOverload_ValidDocument_Passes()
    {
        using var document = JsonDocument.Parse(EntityDefinitionJson);

        var result = Validator.Validate(document.RootElement, DefinitionContractConstants.TypeEntity);

        AssertValid(result);
    }

    [Fact]
    public void Validate_JsonElementOverload_InvalidDocument_ReturnsDiagnostics()
    {
        using var document = JsonDocument.Parse(Mutate(EntityDefinitionJson, root => root.Remove("name")));

        var result = Validator.Validate(document.RootElement);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
        Assert.Equal("customer", diagnostic.DefinitionId);
        Assert.Equal("/", diagnostic.Path);
        Assert.Contains("name", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_UndefinedJsonElement_ReturnsSchemaJsonInvalid()
    {
        var result = Validator.Validate(default(JsonElement));

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaJsonInvalid, diagnostic.Code);
        Assert.Null(diagnostic.DefinitionId);
    }

    [Fact]
    public void Validate_MissingRequiredEnvelopeField_ReturnsSchemaValidationFailed()
    {
        var json = Mutate(EntityDefinitionJson, root => root.Remove("name"));

        var result = Validator.Validate(json);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
        Assert.Equal("customer", diagnostic.DefinitionId);
        Assert.Equal("/", diagnostic.Path);
        Assert.Contains("name", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_MissingNestedRequiredField_ReturnsSchemaValidationFailed()
    {
        var json = Mutate(ApplicationDefinitionJson, root => root["content"]!.AsObject().Remove("display_name"));

        var result = Validator.Validate(json);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
        Assert.Equal("crm_app", diagnostic.DefinitionId);
        Assert.Equal("/content", diagnostic.Path);
        Assert.Contains("display_name", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_MissingDefinitionType_ReturnsSchemaValidationFailed()
    {
        var json = Mutate(EntityDefinitionJson, root => root.Remove("definition_type"));

        var result = Validator.Validate(json);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
        Assert.Equal("/", diagnostic.Path);
        Assert.Contains("definition_type", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_MissingSchemaVersion_ReturnsSchemaValidationFailed()
    {
        var json = Mutate(EntityDefinitionJson, root => root.Remove("schema_version"));

        var result = Validator.Validate(json);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
        Assert.Equal("/", diagnostic.Path);
        Assert.Contains("schema_version", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_UnknownTopLevelProperty_IsRejectedWithJsonPointer()
    {
        var json = Mutate(ApplicationDefinitionJson, root => root["unexpected_property"] = true);

        var result = Validator.Validate(json);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
        Assert.Equal("crm_app", diagnostic.DefinitionId);
        Assert.Equal("/unexpected_property", diagnostic.Path);
        Assert.Contains("unexpected_property", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_UnknownNestedProperty_IsRejectedWithJsonPointer()
    {
        var json = Mutate(EntityDefinitionJson, root => root["content"]!["unexpected_property"] = "x");

        var result = Validator.Validate(json);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
        Assert.Equal("/content/unexpected_property", diagnostic.Path);
        Assert.Contains("unexpected_property", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_UnknownFieldProperty_IsRejectedWithJsonPointer()
    {
        var json = Mutate(EntityDefinitionJson, root => root["content"]!["fields"]![0]!["unexpected_property"] = "x");

        var result = Validator.Validate(json);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
        Assert.Equal("/content/fields/0/unexpected_property", diagnostic.Path);
        Assert.Contains("unexpected_property", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ \"definition_id\": ")]
    [InlineData("{ not-json }")]
    [InlineData("{ \"definition_id\": \"crm_app\", }")]
    public void Validate_InvalidJson_ReturnsSchemaJsonInvalid(string rawJson)
    {
        var result = Validator.Validate(rawJson);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaJsonInvalid, diagnostic.Code);
        Assert.Null(diagnostic.DefinitionId);
        Assert.Equal("/", diagnostic.Path);
        Assert.Contains("not valid JSON", diagnostic.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_EmptyInput_ReturnsSchemaJsonInvalid(string rawJson)
    {
        var result = Validator.Validate(rawJson);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaJsonInvalid, diagnostic.Code);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("42")]
    [InlineData("null")]
    public void Validate_NonObjectDocument_ReturnsSchemaValidationFailed(string rawJson)
    {
        var result = Validator.Validate(rawJson);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
        Assert.Null(diagnostic.DefinitionId);
        Assert.Equal("/", diagnostic.Path);
    }

    [Fact]
    public void Validate_UnsupportedSchemaVersion_ReturnsSchemaVersionUnsupported()
    {
        var json = Mutate(ApplicationDefinitionJson, root => root["schema_version"] = "2.0.0");

        var result = Validator.Validate(json);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaVersionUnsupported, diagnostic.Code);
        Assert.Equal("crm_app", diagnostic.DefinitionId);
        Assert.Equal("/schema_version", diagnostic.Path);
        Assert.Contains("2.0.0", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_NonStringSchemaVersion_ReturnsSchemaVersionUnsupported()
    {
        var json = Mutate(ApplicationDefinitionJson, root => root["schema_version"] = 1);

        var result = Validator.Validate(json);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.SchemaVersionUnsupported, diagnostic.Code);
        Assert.Equal("/schema_version", diagnostic.Path);
    }

    [Fact]
    public void Validate_UnsupportedDefinitionType_ReturnsDefinitionTypeUnsupported()
    {
        var json = Mutate(ApplicationDefinitionJson, root => root["definition_type"] = "workflow");

        var result = Validator.Validate(json);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.DefinitionTypeUnsupported, diagnostic.Code);
        Assert.Equal("crm_app", diagnostic.DefinitionId);
        Assert.Equal("/definition_type", diagnostic.Path);
        Assert.Contains("workflow", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_NonStringDefinitionType_ReturnsDefinitionTypeUnsupported()
    {
        var json = Mutate(ApplicationDefinitionJson, root => root["definition_type"] = 123);

        var result = Validator.Validate(json);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.DefinitionTypeUnsupported, diagnostic.Code);
        Assert.Equal("/definition_type", diagnostic.Path);
    }

    [Fact]
    public void Validate_ExpectedDefinitionTypeMismatch_ReturnsDefinitionTypeUnsupported()
    {
        var result = Validator.Validate(EntityDefinitionJson, DefinitionContractConstants.TypeApplication);

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.DefinitionTypeUnsupported, diagnostic.Code);
        Assert.Equal("customer", diagnostic.DefinitionId);
        Assert.Equal("/definition_type", diagnostic.Path);
        Assert.Contains("does not match", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_ExpectedDefinitionTypeNotSupported_ReturnsDefinitionTypeUnsupported()
    {
        var result = Validator.Validate(ApplicationDefinitionJson, "workflow");

        var diagnostic = SingleDiagnostic(result);
        Assert.Equal(DiagnosticCode.DefinitionTypeUnsupported, diagnostic.Code);
        Assert.Equal("/definition_type", diagnostic.Path);
    }

    [Theory]
    [InlineData("money")]
    [InlineData("quantity")]
    [InlineData("reference")]
    public void Validate_ComplexFieldWithoutTypeConfig_ReturnsSchemaValidationFailed(string fieldType)
    {
        var json = WithSingleField(
            $$"""
            {
              "field_id": "sample_field",
              "name": "Sample Field",
              "type": "{{fieldType}}",
              "required": true
            }
            """);

        var result = Validator.Validate(json);

        Assert.False(result.Valid);
        var diagnostic = Assert.Single(
            result.Diagnostics,
            d => d.Path == "/content/fields/0" && d.Message.Contains("type_config", StringComparison.Ordinal));
        Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("customer", diagnostic.DefinitionId);
    }

    [Fact]
    public void Validate_ComplexFieldWithInvalidTypeConfig_ReturnsSchemaValidationFailed()
    {
        var json = WithSingleField("""
            {
              "field_id": "credit_limit",
              "name": "Credit Limit",
              "type": "money",
              "required": false,
              "type_config": { "currency": "CNY", "precision": 18, "scale": 2 }
            }
            """);

        var result = Validator.Validate(json);

        Assert.False(result.Valid);
        var diagnostic = Assert.Single(
            result.Diagnostics,
            d => d.Path == "/content/fields/0/type_config" && d.Message.Contains("rounding", StringComparison.Ordinal));
        Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void Validate_DecimalHighPrecisionStringDefault_PassesSchemaValidation()
    {
        var json = WithSingleField("""
            {
              "field_id": "high_precision_amount",
              "name": "高精度金额",
              "type": "decimal",
              "required": false,
              "type_config": { "precision": 38, "scale": 18 },
              "default": "12345678901234567890.123456789012345678"
            }
            """);

        var result = Validator.Validate(json);

        AssertValid(result);
    }

    [Fact]
    public void Validate_MultipleErrors_ReturnsAllDiagnosticsInOneCall()
    {
        var json = Mutate(EntityDefinitionJson, root =>
        {
            root.Remove("name");
            root["content"]!.AsObject().Remove("code");
            root["unexpected_property"] = true;
        });

        var result = Validator.Validate(json);

        Assert.False(result.Valid);
        Assert.Equal(3, result.Diagnostics.Count);
        Assert.Equal(3, result.Summary.Errors);
        Assert.Equal(0, result.Summary.Warnings);
        Assert.Equal(0, result.Summary.Infos);

        Assert.All(result.Diagnostics, diagnostic =>
        {
            Assert.Equal(DiagnosticCode.SchemaValidationFailed, diagnostic.Code);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal("customer", diagnostic.DefinitionId);
            Assert.False(string.IsNullOrWhiteSpace(diagnostic.Path));
            Assert.False(string.IsNullOrWhiteSpace(diagnostic.Message));
        });

        Assert.Contains(result.Diagnostics, d => d.Path == "/" && d.Message.Contains("name", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Path == "/content" && d.Message.Contains("code", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Path == "/unexpected_property");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"definition_type\":null}")]
    [InlineData("{\"definition_id\":\"x\",\"definition_type\":\"entity\",\"schema_version\":\"1.0.0\"}")]
    public void Validate_MalformedDocuments_ReturnDiagnosticsWithoutThrowing(string rawJson)
    {
        var result = Validator.Validate(rawJson);

        Assert.False(result.Valid);
        Assert.NotEmpty(result.Diagnostics);
        Assert.Equal(result.Diagnostics.Count, result.Summary.Errors);
        Assert.All(result.Diagnostics, diagnostic =>
        {
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.False(string.IsNullOrWhiteSpace(diagnostic.Code));
            Assert.False(string.IsNullOrWhiteSpace(diagnostic.Path));
            Assert.False(string.IsNullOrWhiteSpace(diagnostic.Message));
        });
    }

    [Fact]
    public void CreateDefault_LocatesSchemasRelativeToRepositoryRoot()
    {
        Assert.True(Path.IsPathRooted(Validator.SchemasRootPath));
        Assert.EndsWith(
            Path.Combine("definitions", "schemas"),
            Validator.SchemasRootPath,
            StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(Validator.SchemasRootPath, "common", "definition-envelope.schema.json")));
        Assert.True(File.Exists(Path.Combine(Validator.SchemasRootPath, "definition", "application.schema.json")));
        Assert.True(File.Exists(Path.Combine(Validator.SchemasRootPath, "definition", "field.schema.json")));
        Assert.True(File.Exists(Path.Combine(Validator.SchemasRootPath, "definition", "entity.schema.json")));
        Assert.True(File.Exists(Path.Combine(Validator.SchemasRootPath, "definition", "relationship.schema.json")));
    }

    [Fact]
    public void Constructor_WithCustomSchemasRootPath_LoadsSchemas()
    {
        var schemasRoot = Path.Combine(JsonDefinitionSchemaValidator.FindRepositoryRoot(), "definitions", "schemas");

        var validator = new JsonDefinitionSchemaValidator(schemasRoot);

        Assert.Equal(Path.GetFullPath(schemasRoot), validator.SchemasRootPath);
        AssertValid(validator.Validate(ApplicationDefinitionJson));
    }

    [Fact]
    public void Constructor_WithMissingDirectory_ThrowsDirectoryNotFoundException()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), "lowcode-missing-schemas-" + Guid.NewGuid().ToString("N"));

        Assert.Throws<DirectoryNotFoundException>(() => new JsonDefinitionSchemaValidator(missingPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_WithEmptyPath_ThrowsArgumentException(string schemasRootPath)
    {
        Assert.Throws<ArgumentException>(() => new JsonDefinitionSchemaValidator(schemasRootPath));
    }

    private static void AssertValid(ValidationResult result)
    {
        Assert.True(result.Valid);
        Assert.Equal(0, result.Summary.Errors);
        Assert.Equal(0, result.Summary.Warnings);
        Assert.Equal(0, result.Summary.Infos);
        Assert.Empty(result.Diagnostics);
    }

    private static Diagnostic SingleDiagnostic(ValidationResult result)
    {
        Assert.False(result.Valid);
        Assert.Equal(1, result.Summary.Errors);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.False(string.IsNullOrWhiteSpace(diagnostic.Code));
        Assert.False(string.IsNullOrWhiteSpace(diagnostic.Path));
        Assert.False(string.IsNullOrWhiteSpace(diagnostic.Message));
        return diagnostic;
    }

    private static string Mutate(string json, Action<JsonObject> mutate)
    {
        var node = JsonNode.Parse(json) as JsonObject
            ?? throw new InvalidOperationException("Test document must be a JSON object.");
        mutate(node);
        return node.ToJsonString();
    }

    private static string WithSingleField(string fieldJson)
        => Mutate(EntityDefinitionJson, root =>
        {
            var fields = root["content"]!["fields"]!.AsArray();
            fields.Clear();
            fields.Add(JsonNode.Parse(fieldJson));
        });
}
