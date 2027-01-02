using System.Text.Json;
using LowCodePlatform.Definition.Application.Schema;
using LowCodePlatform.Definition.Application.Validation;
using LowCodePlatform.Definition.Contracts;
using Xunit;
using static LowCodePlatform.Definition.UnitTests.Validation.ValidationTestSupport;

namespace LowCodePlatform.Definition.UnitTests.Validation;

public sealed class DefinitionValidationPipelineTests
{
    [Fact]
    public void CreateDefault_RegistersAllComposableValidators()
    {
        var pipeline = DefinitionValidationPipeline.CreateDefault();

        Assert.Equal(
            ["application", "entity", "field", "computed_field", "reference", "relationship", "version"],
            pipeline.Validators.Select(validator => validator.Name).ToArray());
    }

    [Fact]
    public async Task ValidPackage_ProducesValidResult()
    {
        var pipeline = DefinitionValidationPipeline.CreateDefault();

        var diagnostics = await pipeline.ValidateAsync(Context(ValidPackage()));
        var result = ValidationResult.FromDiagnostics(diagnostics);

        Assert.Empty(diagnostics);
        Assert.True(result.Valid);
        Assert.Equal(0, result.Summary.Errors);
    }

    [Fact]
    public async Task BrokenPackage_AggregatesDiagnosticsDeterministically()
    {
        var application = ApplicationDefinition(entities: """["customer", "ghost"]""");
        var customer = Entity(
            "customer",
            "Customer",
            "[" + Field("created_at", "datetime") + ", " + Field("created_at", "datetime") + "]",
            version: 0);
        var order = Entity(
            "sales_order",
            "SalesOrder",
            "[" + ReferenceField("customer_id", "ghost_customer") + "]");
        var relationship = Relationship(
            "customer_orders",
            "one_to_many",
            "customer",
            "sales_order",
            """{ "source_key": "id", "target_field_id": "missing_field" }""",
            ownership: "aggregate_child",
            deletePolicy: "set_null");
        var definitions = new[] { application, customer, order, relationship };
        var pipeline = DefinitionValidationPipeline.CreateDefault();

        var first = await pipeline.ValidateAsync(Context(definitions));
        var second = await pipeline.ValidateAsync(Context(definitions));

        var firstProjection = first
            .Select(d => (d.Code, d.DefinitionId, d.Path, d.RelatedDefinitionId))
            .ToArray();
        var secondProjection = second
            .Select(d => (d.Code, d.DefinitionId, d.Path, d.RelatedDefinitionId))
            .ToArray();

        Assert.Equal(firstProjection, secondProjection);
        Assert.Contains(first, d => d.Code == DiagnosticCode.ApplicationReferenceNotFound);
        Assert.Contains(first, d => d.Code == DiagnosticCode.FieldSystemNameConflict);
        Assert.Contains(first, d => d.Code == DiagnosticCode.FieldIdDuplicate);
        Assert.Contains(first, d => d.Code == DiagnosticCode.ReferenceTargetEntityNotFound);
        Assert.Contains(first, d => d.Code == DiagnosticCode.RelationshipMappingFieldNotFound);
        Assert.Contains(first, d => d.Code == DiagnosticCode.RelationshipDeletePolicyInvalid);
        Assert.Contains(first, d => d.Code == DiagnosticCode.DefinitionVersionInvalid);
    }

    [Fact]
    public async Task ValidateAsync_DoesNotMutateInputDefinitions()
    {
        var definitions = ValidPackage();
        var before = definitions.Select(definition => JsonSerializer.Serialize(definition)).ToArray();
        var pipeline = DefinitionValidationPipeline.CreateDefault();

        await pipeline.ValidateAsync(Context(definitions));

        var after = definitions.Select(definition => JsonSerializer.Serialize(definition)).ToArray();
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task ValidateAsync_WithCanceledToken_ThrowsOperationCanceledException()
    {
        var pipeline = DefinitionValidationPipeline.CreateDefault();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            pipeline.ValidateAsync(Context(ValidPackage()), new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task SalesDemoPackage_PassesSemanticValidation()
    {
        var repositoryRoot = JsonDefinitionSchemaValidator.FindRepositoryRoot();
        var packageRoot = Path.Combine(repositoryRoot, "definitions", "applications", "sales-demo");
        var files = Directory.GetFiles(packageRoot, "*.json", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        var definitions = files
            .Select(path => JsonSerializer.Deserialize<DefinitionDocument>(File.ReadAllText(path)))
            .OfType<DefinitionDocument>()
            .ToArray();
        var pipeline = DefinitionValidationPipeline.CreateDefault();

        var diagnostics = await pipeline.ValidateAsync(Context(definitions));

        Assert.Equal(8, definitions.Length);
        Assert.Empty(diagnostics);
    }
}
