using LowCodePlatform.Definition.Application.Validation;
using LowCodePlatform.Definition.Contracts;
using Xunit;
using static LowCodePlatform.Definition.UnitTests.Validation.ValidationTestSupport;

namespace LowCodePlatform.Definition.UnitTests.Validation;

public sealed class ReferenceValidatorTests
{
    [Fact]
    public async Task ReferenceFieldTargetEntityMissing_ProducesReferenceTargetEntityNotFound()
    {
        var order = Entity(
            "sales_order",
            "SalesOrder",
            "[" + ReferenceField("customer_id", "ghost_customer") + "]");

        var diagnostics = await ValidateAsync(new ReferenceValidator(), order);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.ReferenceTargetEntityNotFound);
        Assert.Equal("sales_order", diagnostic.DefinitionId);
        Assert.Equal("ghost_customer", diagnostic.RelatedDefinitionId);
        Assert.Equal("content.fields[0].type_config.target_entity_id", diagnostic.Path);
    }

    [Fact]
    public async Task ValidPackage_ProducesNoDiagnostics()
    {
        var diagnostics = await ValidateAsync(new ReferenceValidator(), ValidPackage());

        Assert.Empty(diagnostics);
    }
}
