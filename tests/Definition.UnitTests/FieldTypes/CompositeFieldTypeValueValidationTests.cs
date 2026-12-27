using LowCodePlatform.Definition.Domain.FieldTypes;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.FieldTypes;

public sealed class CompositeFieldTypeValueValidationTests
{
    private const string MoneyConfigJson = """{"currency":"CNY","precision":18,"scale":2,"rounding":"half_up"}""";
    private const string QuantityConfigJson = """{"precision":18,"scale":4,"unit":"件"}""";
    private const string ReferenceConfigJson = """{"target_entity_id":"customer"}""";
    private const string EnumConfigJson = """{"values":["draft","submitted","approved"]}""";

    // ---------- money ----------

    [Theory]
    [InlineData("""{"amount":"100.50","currency":"CNY"}""")]
    [InlineData("""{"amount":"100.50"}""")]
    [InlineData("""{"amount":"100.5","currency":"CNY"}""")]
    [InlineData("""{"amount":"0","currency":"CNY"}""")]
    [InlineData("""{"amount":"-0.01","currency":"CNY"}""")]
    [InlineData("""{"amount":"1234567890123456.78","currency":"CNY"}""")]
    [InlineData("""{"amount":100.50,"currency":"CNY"}""")]
    public void Money_ValidValue_IsAccepted(string valueJson)
    {
        var result = Validate("money", valueJson, MoneyConfigJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [InlineData("""{"amount":"100.500","currency":"CNY"}""")]
    [InlineData("""{"amount":"100.50","currency":"USD"}""")]
    [InlineData("""{"amount":"100.50","currency":"cny"}""")]
    [InlineData("""{"amount":"100.50","currency":123}""")]
    [InlineData("""{"amount":"100.50","currency":null}""")]
    [InlineData("""{"amount":"100.50","extra":1}""")]
    [InlineData("""{"amount":"100.50","currency":"CNY","note":"x"}""")]
    [InlineData("""{"currency":"CNY"}""")]
    [InlineData("""{"amount":null,"currency":"CNY"}""")]
    [InlineData("""{"amount":"12345678901234567.89","currency":"CNY"}""")]
    [InlineData("""{"amount":"1e3","currency":"CNY"}""")]
    [InlineData("""{"amount":"01.50","currency":"CNY"}""")]
    [InlineData("""{"amount":true}""")]
    [InlineData("""{"amount":[]}""")]
    [InlineData("\"100.50\"")]
    [InlineData("""100.50""")]
    [InlineData("""[]""")]
    [InlineData("""{}""")]
    public void Money_InvalidValue_IsRejected(string valueJson)
    {
        var result = Validate("money", valueJson, MoneyConfigJson);

        AssertInvalidValue(result);
    }

    [Fact]
    public void Money_InvalidTypeConfig_IsRejectedDuringValueValidation()
    {
        var result = Validate("money", """{"amount":"100.50","currency":"CNY"}""", """{"currency":"CNY","precision":18,"scale":2}""");

        Assert.False(result.IsValid);
        Assert.Equal(FieldTypeErrorCodes.TypeConfigInvalid, result.ErrorCode);
    }

    [Fact]
    public void Money_MissingTypeConfig_IsRejected()
    {
        var result = Validate("money", """{"amount":"100.50","currency":"CNY"}""", typeConfigJson: null);

        Assert.False(result.IsValid);
        Assert.Equal(FieldTypeErrorCodes.TypeConfigInvalid, result.ErrorCode);
    }

    [Fact]
    public void Money_HighPrecisionDecimalString_IsAcceptedWithoutFloatingPointLoss()
    {
        const string config = """{"currency":"CNY","precision":38,"scale":10,"rounding":"half_up"}""";
        const string maxValue = """{"amount":"1234567890123456789012345678.1234567890","currency":"CNY"}""";
        const string numericLiteral = """{"amount":1234567890123456789012345678.1234567890,"currency":"CNY"}""";
        const string tooManyIntegerDigits = """{"amount":"12345678901234567890123456789.1234567890","currency":"CNY"}""";
        const string tooManyFractionDigits = """{"amount":"1234567890123456789012345678.12345678901","currency":"CNY"}""";

        Assert.True(Validate("money", maxValue, config).IsValid);
        Assert.True(Validate("money", numericLiteral, config).IsValid);
        AssertInvalidValue(Validate("money", tooManyIntegerDigits, config));
        AssertInvalidValue(Validate("money", tooManyFractionDigits, config));
    }

    // ---------- quantity ----------

    [Theory]
    [InlineData("""{"value":"12.3456","unit":"件"}""")]
    [InlineData("""{"value":"12.3456"}""")]
    [InlineData("""{"value":"0","unit":"件"}""")]
    [InlineData("""{"value":"-1.5"}""")]
    [InlineData("""{"value":"12345678901234.5678","unit":"件"}""")]
    [InlineData("""{"value":12.3456,"unit":"件"}""")]
    public void Quantity_ValidValue_IsAccepted(string valueJson)
    {
        var result = Validate("quantity", valueJson, QuantityConfigJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [InlineData("""{"value":"12.34567","unit":"件"}""")]
    [InlineData("""{"value":"12.3456","unit":"箱"}""")]
    [InlineData("""{"value":"12.3456","unit":""}""")]
    [InlineData("""{"value":"12.3456","unit":12}""")]
    [InlineData("""{"value":"12.3456","extra":1}""")]
    [InlineData("""{"unit":"件"}""")]
    [InlineData("""{"value":null,"unit":"件"}""")]
    [InlineData("""{"value":"123456789012345.5678","unit":"件"}""")]
    [InlineData("""{"value":"1e2","unit":"件"}""")]
    [InlineData("""{"value":true,"unit":"件"}""")]
    [InlineData("\"12.3456\"")]
    [InlineData("""12.3456""")]
    [InlineData("""[]""")]
    [InlineData("""{}""")]
    public void Quantity_InvalidValue_IsRejected(string valueJson)
    {
        var result = Validate("quantity", valueJson, QuantityConfigJson);

        AssertInvalidValue(result);
    }

    [Fact]
    public void Quantity_InvalidTypeConfig_IsRejectedDuringValueValidation()
    {
        var result = Validate("quantity", """{"value":"12.3456","unit":"件"}""", """{"precision":18,"scale":4}""");

        Assert.False(result.IsValid);
        Assert.Equal(FieldTypeErrorCodes.TypeConfigInvalid, result.ErrorCode);
    }

    [Fact]
    public void Quantity_MissingTypeConfig_IsRejected()
    {
        var result = Validate("quantity", """{"value":"12.3456","unit":"件"}""", typeConfigJson: null);

        Assert.False(result.IsValid);
        Assert.Equal(FieldTypeErrorCodes.TypeConfigInvalid, result.ErrorCode);
    }

    // ---------- reference ----------

    [Theory]
    [InlineData("\"customer\"")]
    [InlineData("\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\"")]
    [InlineData("\"CUST-001\"")]
    [InlineData("\"a\"")]
    public void Reference_ValidValue_IsAccepted(string valueJson)
    {
        var result = Validate("reference", valueJson, ReferenceConfigJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Fact]
    public void Reference_ValueAtMaxLength200_IsAccepted()
    {
        var value = new string('a', 200);

        var result = Validate("reference", $"\"{value}\"", ReferenceConfigJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("null")]
    public void Reference_InvalidValue_IsRejected(string valueJson)
    {
        var result = Validate("reference", valueJson, ReferenceConfigJson);

        AssertInvalidValue(result);
    }

    [Fact]
    public void Reference_ValueLongerThan200_IsRejected()
    {
        var value = new string('a', 201);

        var result = Validate("reference", $"\"{value}\"", ReferenceConfigJson);

        AssertInvalidValue(result);
    }

    // ---------- enum ----------

    [Theory]
    [InlineData("\"draft\"")]
    [InlineData("\"submitted\"")]
    [InlineData("\"approved\"")]
    public void Enum_ValidValue_IsAccepted(string valueJson)
    {
        var result = Validate("enum", valueJson, EnumConfigJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [InlineData("\"DRAFT\"")]
    [InlineData("\"pending\"")]
    [InlineData("\"\"")]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("null")]
    public void Enum_InvalidValue_IsRejected(string valueJson)
    {
        var result = Validate("enum", valueJson, EnumConfigJson);

        AssertInvalidValue(result);
    }

    [Fact]
    public void Enum_InvalidTypeConfig_IsRejectedDuringValueValidation()
    {
        var result = Validate("enum", "\"draft\"", """{"values":["draft","draft"]}""");

        Assert.False(result.IsValid);
        Assert.Equal(FieldTypeErrorCodes.TypeConfigInvalid, result.ErrorCode);
    }

    [Fact]
    public void Enum_MissingTypeConfig_IsRejected()
    {
        var result = Validate("enum", "\"draft\"", typeConfigJson: null);

        Assert.False(result.IsValid);
        Assert.Equal(FieldTypeErrorCodes.TypeConfigInvalid, result.ErrorCode);
    }

    private static FieldValueValidationResult Validate(string typeId, string valueJson, string? typeConfigJson) =>
        FieldTypeTestSupport.Type(typeId).ValidateValue(
            FieldTypeTestSupport.Json(valueJson),
            FieldTypeTestSupport.Context(typeConfigJson is null ? null : FieldTypeTestSupport.Json(typeConfigJson)));

    private static void AssertInvalidValue(FieldValueValidationResult result)
    {
        Assert.False(result.IsValid);
        Assert.Equal(FieldTypeErrorCodes.ValueInvalid, result.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }
}
