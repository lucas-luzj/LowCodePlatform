using LowCodePlatform.Definition.Application.Validation;
using LowCodePlatform.Definition.Contracts;
using Xunit;
using static LowCodePlatform.Definition.UnitTests.Validation.ValidationTestSupport;

namespace LowCodePlatform.Definition.UnitTests.Validation;

public sealed class EntityValidatorTests
{
    [Fact]
    public async Task DuplicateEntityId_ProducesEntityIdDuplicate()
    {
        var first = Entity("customer", "Customer", "[" + Field("customer_code", "string") + "]");
        var second = Entity("customer", "CustomerAlias", "[" + Field("customer_code", "string") + "]");

        var diagnostics = await ValidateAsync(new EntityValidator(), first, second);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.EntityIdDuplicate);
        Assert.Equal("customer", diagnostic.DefinitionId);
        Assert.Equal("definition_id", diagnostic.Path);
    }

    [Fact]
    public async Task DuplicateEntityCode_ProducesEntityCodeDuplicate()
    {
        var first = Entity("customer", "Customer", "[" + Field("customer_code", "string") + "]");
        var second = Entity("customer_alias", "Customer", "[" + Field("customer_code", "string") + "]");

        var diagnostics = await ValidateAsync(new EntityValidator(), first, second);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.EntityCodeDuplicate);
        Assert.Equal("customer_alias", diagnostic.DefinitionId);
        Assert.Equal("customer", diagnostic.RelatedDefinitionId);
        Assert.Equal("content.code", diagnostic.Path);
    }

    [Fact]
    public async Task ValidPackage_ProducesNoDiagnostics()
    {
        var diagnostics = await ValidateAsync(new EntityValidator(), ValidPackage());

        Assert.Empty(diagnostics);
    }
}
