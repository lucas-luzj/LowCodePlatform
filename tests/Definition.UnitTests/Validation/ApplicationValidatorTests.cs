using LowCodePlatform.Definition.Application.Validation;
using LowCodePlatform.Definition.Contracts;
using Xunit;
using static LowCodePlatform.Definition.UnitTests.Validation.ValidationTestSupport;

namespace LowCodePlatform.Definition.UnitTests.Validation;

public sealed class ApplicationValidatorTests
{
    [Fact]
    public async Task DuplicateApplicationId_ProducesApplicationIdDuplicate()
    {
        var diagnostics = await ValidateAsync(
            new ApplicationValidator(),
            ApplicationDefinition(),
            ApplicationDefinition());

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.ApplicationIdDuplicate);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("sales_demo", diagnostic.DefinitionId);
        Assert.Equal("definition_id", diagnostic.Path);
    }

    [Fact]
    public async Task MissingReferencedEntity_ProducesApplicationReferenceNotFound()
    {
        var application = ApplicationDefinition(
            entities: """["customer", "missing_entity"]""",
            relationships: """["customer_orders"]""");

        var diagnostics = await ValidateAsync(
            new ApplicationValidator(),
            application,
            ValidCustomer(),
            ValidRelationship());

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.ApplicationReferenceNotFound);
        Assert.Equal("missing_entity", diagnostic.RelatedDefinitionId);
        Assert.Equal("content.definition_references.entities[1]", diagnostic.Path);
    }

    [Fact]
    public async Task MissingReferencedRelationship_ProducesApplicationReferenceNotFound()
    {
        var application = ApplicationDefinition(
            entities: """["customer"]""",
            relationships: """["missing_relationship"]""");

        var diagnostics = await ValidateAsync(
            new ApplicationValidator(),
            application,
            ValidCustomer());

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.ApplicationReferenceNotFound);
        Assert.Equal("missing_relationship", diagnostic.RelatedDefinitionId);
        Assert.Equal("content.definition_references.relationships[0]", diagnostic.Path);
    }

    [Fact]
    public async Task ValidPackage_ProducesNoDiagnostics()
    {
        var diagnostics = await ValidateAsync(new ApplicationValidator(), ValidPackage());

        Assert.Empty(diagnostics);
    }
}
