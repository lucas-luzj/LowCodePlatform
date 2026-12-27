using LowCodePlatform.Definition.Application.Validation;
using LowCodePlatform.Definition.Contracts;
using Xunit;
using static LowCodePlatform.Definition.UnitTests.Validation.ValidationTestSupport;

namespace LowCodePlatform.Definition.UnitTests.Validation;

public sealed class FieldValidatorTests
{
    [Fact]
    public async Task DuplicateFieldIdWithinEntity_ProducesFieldIdDuplicate()
    {
        var entity = Entity(
            "customer",
            "Customer",
            "[" + Field("customer_code", "string") + ", " + Field("customer_code", "string") + "]");

        var diagnostics = await ValidateAsync(new FieldValidator(), entity);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.FieldIdDuplicate);
        Assert.Equal("customer", diagnostic.DefinitionId);
        Assert.Equal("content.fields[1].field_id", diagnostic.Path);
    }

    [Fact]
    public async Task UnknownFieldType_ProducesFieldTypeUnknown()
    {
        var entity = Entity("customer", "Customer", "[" + Field("customer_code", "unknown_type") + "]");

        var diagnostics = await ValidateAsync(new FieldValidator(), entity);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.FieldTypeUnknown);
        Assert.Equal("content.fields[0].type", diagnostic.Path);
    }

    [Fact]
    public async Task InvalidDefaultValue_ProducesFieldDefaultInvalid()
    {
        var entity = Entity(
            "customer",
            "Customer",
            "[" + Field("level", "integer", "\"default\": \"not-an-integer\"") + "]");

        var diagnostics = await ValidateAsync(new FieldValidator(), entity);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.FieldDefaultInvalid);
        Assert.Equal("content.fields[0].default", diagnostic.Path);
    }

    [Fact]
    public async Task SystemFieldNameConflict_ProducesFieldSystemNameConflict()
    {
        var entity = Entity("customer", "Customer", "[" + Field("created_at", "datetime") + "]");

        var diagnostics = await ValidateAsync(new FieldValidator(), entity);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.FieldSystemNameConflict);
        Assert.Equal("content.fields[0].field_id", diagnostic.Path);
    }

    [Fact]
    public async Task ValidDefaults_ProduceNoDiagnostics()
    {
        var entity = Entity(
            "sales_order",
            "SalesOrder",
            "[" +
            Field("level", "integer", "\"default\": 5") + ", " +
            Field(
                "status",
                "enum",
                """ "type_config": { "values": ["draft", "submitted"] }, "default": "draft" """) +
            "]");

        var diagnostics = await ValidateAsync(new FieldValidator(), entity);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task DecimalDefault_HighPrecisionStrings_AreAcceptedWithoutPrecisionLoss()
    {
        var entity = Entity(
            "sales_order",
            "SalesOrder",
            "[" +
            Field(
                "high_precision_amount",
                "decimal",
                """ "type_config": { "precision": 38, "scale": 18 }, "default": "12345678901234567890.123456789012345678" """) + ", " +
            Field(
                "max_integer_amount",
                "decimal",
                """ "type_config": { "precision": 38, "scale": 0 }, "default": "99999999999999999999999999999999999999" """) +
            "]");

        var diagnostics = await ValidateAsync(new FieldValidator(), entity);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task DecimalDefault_ExceedingPrecision_ProducesFieldDefaultInvalid()
    {
        var entity = Entity(
            "sales_order",
            "SalesOrder",
            "[" +
            Field(
                "too_large_amount",
                "decimal",
                """ "type_config": { "precision": 38, "scale": 18 }, "default": "123456789012345678901.123456789012345678" """) +
            "]");

        var diagnostics = await ValidateAsync(new FieldValidator(), entity);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.FieldDefaultInvalid);
        Assert.Equal("content.fields[0].default", diagnostic.Path);
    }

    [Fact]
    public async Task ValidPackage_ProducesNoDiagnostics()
    {
        var diagnostics = await ValidateAsync(new FieldValidator(), ValidPackage());

        Assert.Empty(diagnostics);
    }
}
