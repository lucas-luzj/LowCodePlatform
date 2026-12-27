using LowCodePlatform.Definition.Application.Validation;
using LowCodePlatform.Definition.Contracts;
using Xunit;
using static LowCodePlatform.Definition.UnitTests.Validation.ValidationTestSupport;

namespace LowCodePlatform.Definition.UnitTests.Validation;

public sealed class VersionValidatorTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DefinitionVersionBelowOne_ProducesDefinitionVersionInvalid(int version)
    {
        var entity = Entity("customer", "Customer", "[" + Field("customer_code", "string") + "]", version: version);

        var diagnostics = await ValidateAsync(new VersionValidator(), entity);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.DefinitionVersionInvalid);
        Assert.Equal("customer", diagnostic.DefinitionId);
        Assert.Equal("definition_version", diagnostic.Path);
    }

    [Fact]
    public async Task ApplicationIdMismatch_ProducesApplicationContextMismatch()
    {
        var entity = Entity(
            "customer",
            "Customer",
            "[" + Field("customer_code", "string") + "]",
            appId: "other_app");

        var diagnostics = await ValidateAsync(new VersionValidator(), entity);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.ApplicationContextMismatch);
        Assert.Equal("customer", diagnostic.DefinitionId);
        Assert.Equal("sales_demo", diagnostic.RelatedDefinitionId);
        Assert.Equal("application_id", diagnostic.Path);
    }

    [Fact]
    public async Task ValidPackage_ProducesNoDiagnostics()
    {
        var diagnostics = await ValidateAsync(new VersionValidator(), ValidPackage());

        Assert.Empty(diagnostics);
    }
}
