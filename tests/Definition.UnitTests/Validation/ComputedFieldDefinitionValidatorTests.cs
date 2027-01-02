using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Application.Schema;
using LowCodePlatform.Definition.Application.Validation;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.Validation;

public sealed class ComputedFieldDefinitionValidatorTests
{
    private static readonly string Sample = File.ReadAllText(Path.Combine(
        JsonDefinitionSchemaValidator.FindRepositoryRoot(),
        "definitions",
        "schemas",
        "definition",
        "samples",
        "valid-computed-entity-1.1.0.json"));

    [Fact]
    public async Task Validate_ValidComputedFieldDefinition_Passes()
    {
        var diagnostics = await ValidateAsync(Sample);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Validate_LocalFieldReferenceIsTypeCheckedAgainstTargetField()
    {
        var json = Mutate(Sample, root =>
        {
            root["content"]!["fields"]!.AsArray()[^1]!["type"] = "string";
            root["content"]!["fields"]!.AsArray()[^1]!["computed"]!["result_type"] = "string";
            root["content"]!["fields"]!.AsArray()[^1]!["computed"]!["expression"] =
                new JsonObject { ["kind"] = "field_ref", ["field"] = "order_no" };
            root["content"]!["fields"]!.AsArray()[^1]!["computed"]!["dependencies"] = new JsonArray("order_no");
        });

        var diagnostics = await ValidateAsync(json);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Validate_ComputedFieldIdentityMustMatchContainingField()
    {
        var json = Mutate(Sample, root =>
            root["content"]!["fields"]!.AsArray()[^1]!["computed"]!["field_id"] = "different_field");

        var diagnostics = await ValidateAsync(json);

        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Code == DiagnosticCode.ComputedFieldDefinitionInvalid
            && diagnostic.Path!.EndsWith(".field_id", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Validate_DeclaredDependenciesMustMatchExpressionReferences()
    {
        var json = Mutate(Sample, root =>
            root["content"]!["fields"]!.AsArray()[^1]!["computed"]!["dependencies"] = new JsonArray("order_no"));

        var diagnostics = await ValidateAsync(json);

        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Code == DiagnosticCode.ComputedFieldDefinitionInvalid
            && diagnostic.Path!.EndsWith(".dependencies", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Validate_ComputedFieldDependencyCycleIsRejected()
    {
        var json = Mutate(Sample, root =>
        {
            var fields = root["content"]!["fields"]!.AsArray();
            fields[^1]!["computed"]!["expression"] =
                new JsonObject { ["kind"] = "field_ref", ["field"] = "is_priority_2" };
            fields[^1]!["computed"]!["dependencies"] = new JsonArray("is_priority_2");
            fields.Add(new JsonObject
            {
                ["field_id"] = "is_priority_2",
                ["name"] = "是否优先订单副本",
                ["type"] = "boolean",
                ["required"] = false,
                ["readonly"] = true,
                ["computed"] = new JsonObject
                {
                    ["schema_version"] = "1.0.0",
                    ["field_id"] = "is_priority_2",
                    ["mode"] = "display",
                    ["result_type"] = "boolean",
                    ["expression"] = new JsonObject { ["kind"] = "field_ref", ["field"] = "is_priority" },
                    ["dependencies"] = new JsonArray("is_priority"),
                    ["expression_version"] = 2
                }
            });
        });

        var diagnostics = await ValidateAsync(json);

        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Code == DiagnosticCode.ComputedFieldDependencyCycle);
    }

    [Fact]
    public async Task Validate_ExpressionResultTypeMustMatchFieldType()
    {
        var json = Mutate(Sample, root =>
        {
            root["content"]!["fields"]!.AsArray()[^1]!["type"] = "string";
            root["content"]!["fields"]!.AsArray()[^1]!["computed"]!["result_type"] = "string";
        });

        var diagnostics = await ValidateAsync(json);

        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Code == DiagnosticCode.ComputedFieldDefinitionInvalid
            && diagnostic.Path!.EndsWith(".result_type", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Validate_UnknownLocalFieldReferenceIsRejected()
    {
        var json = Mutate(Sample, root =>
        {
            root["content"]!["fields"]!.AsArray()[^1]!["computed"]!["expression"] =
                new JsonObject { ["kind"] = "field_ref", ["field"] = "missing_field" };
            root["content"]!["fields"]!.AsArray()[^1]!["computed"]!["dependencies"] = new JsonArray("missing_field");
        });

        var diagnostics = await ValidateAsync(json);

        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Code == DiagnosticCode.ComputedFieldDefinitionInvalid
            && diagnostic.Path!.EndsWith(".expression", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Validate_ComputedFieldMustBeReadonlyAndCannotHaveDefault()
    {
        var json = Mutate(Sample, root =>
        {
            root["content"]!["fields"]!.AsArray()[^1]!["readonly"] = false;
            root["content"]!["fields"]!.AsArray()[^1]!["default"] = true;
        });

        var diagnostics = await ValidateAsync(json);

        Assert.Equal(2, diagnostics.Count(diagnostic =>
            diagnostic.Code == DiagnosticCode.ComputedFieldDefinitionInvalid));
    }

    [Fact]
    public async Task Validate_ComputedExpressionRejectsLegacyContextReference()
    {
        var json = Mutate(Sample, root =>
            root["content"]!["fields"]!.AsArray()[^1]!["computed"]!["expression"] =
                new JsonObject { ["kind"] = "context_ref", ["name"] = "principal_id" });

        var diagnostics = await ValidateAsync(json);

        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Code == DiagnosticCode.ComputedFieldDefinitionInvalid
            && diagnostic.Path!.EndsWith(".expression", StringComparison.Ordinal));
    }

    private static async Task<IReadOnlyList<Diagnostic>> ValidateAsync(string json)
    {
        var document = JsonSerializer.Deserialize<DefinitionDocument>(json)!;
        var context = new DefinitionValidationContext
        {
            ApplicationId = document.ApplicationId,
            Definitions = [document],
            FieldTypes = DefaultFieldTypeRegistry.Create()
        };
        return await new ComputedFieldDefinitionValidator().ValidateAsync(context);
    }

    private static string Mutate(string json, Action<JsonObject> mutation)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        mutation(root);
        return root.ToJsonString();
    }
}
