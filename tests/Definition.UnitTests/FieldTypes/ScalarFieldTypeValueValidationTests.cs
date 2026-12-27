using System.Text.Json;
using LowCodePlatform.Definition.Domain.FieldTypes;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.FieldTypes;

public sealed class ScalarFieldTypeValueValidationTests
{
    private const string DecimalConfigJson = """{"precision":10,"scale":2}""";

    public static IEnumerable<object[]> AllTypeIds =>
        new[]
        {
            "string", "integer", "decimal", "boolean", "date", "datetime", "uuid",
            "enum", "money", "quantity", "reference", "phone", "email",
            "file", "array", "object"
        }.Select(typeId => new object[] { typeId });

    // ---------- string ----------

    [Theory]
    [InlineData("\"abc\"")]
    [InlineData("\"\"")]
    [InlineData("\"123\"")]
    public void String_ValidValue_IsAccepted(string valueJson)
    {
        Assert.True(Validate("string", valueJson).IsValid);
    }

    [Theory]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void String_NonStringValue_IsRejected(string valueJson)
    {
        AssertInvalidValue(Validate("string", valueJson));
    }

    // ---------- integer ----------

    [Theory]
    [InlineData("42")]
    [InlineData("-7")]
    [InlineData("0")]
    [InlineData("9007199254740993")]
    [InlineData("999999999999999999999999999999999999999999999")]
    public void Integer_ValidValue_IsAccepted(string valueJson)
    {
        Assert.True(Validate("integer", valueJson).IsValid);
    }

    [Theory]
    [InlineData("\"42\"")]
    [InlineData("1.5")]
    [InlineData("1.0")]
    [InlineData("1e3")]
    [InlineData("true")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Integer_InvalidValue_IsRejected(string valueJson)
    {
        AssertInvalidValue(Validate("integer", valueJson));
    }

    // ---------- decimal ----------

    [Theory]
    [InlineData("\"12345678.90\"")]
    [InlineData("\"1.2\"")]
    [InlineData("\"0.00\"")]
    [InlineData("\"-0.01\"")]
    [InlineData("\"0\"")]
    [InlineData("\"-42\"")]
    [InlineData("\"100.00\"")]
    [InlineData("12.34")]
    [InlineData("0")]
    [InlineData("-0.01")]
    [InlineData("100.50")]
    public void Decimal_ValidCanonicalValue_IsAccepted(string valueJson)
    {
        var result = Validate("decimal", valueJson, DecimalConfigJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [InlineData("\"123456789.00\"")]
    [InlineData("\"1.234\"")]
    [InlineData("\"01.5\"")]
    [InlineData("\"+1.5\"")]
    [InlineData("\".5\"")]
    [InlineData("\"1.\"")]
    [InlineData("\"1,5\"")]
    [InlineData("\" 1.5\"")]
    [InlineData("\"1.5 \"")]
    [InlineData("\"1e5\"")]
    [InlineData("\"NaN\"")]
    [InlineData("\"Infinity\"")]
    [InlineData("\"abc\"")]
    [InlineData("\"\"")]
    [InlineData("\"-\"")]
    [InlineData("\"1.2.3\"")]
    [InlineData("\"--1\"")]
    [InlineData("\"1.5\\n\"")]
    [InlineData("1.234")]
    [InlineData("1e2")]
    [InlineData("true")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Decimal_InvalidValue_IsRejected(string valueJson)
    {
        var result = Validate("decimal", valueJson, DecimalConfigJson);

        AssertInvalidValue(result);
    }

    [Fact]
    public void Decimal_MissingTypeConfig_IsRejected()
    {
        var result = Validate("decimal", "\"1.5\"", typeConfigJson: null);

        Assert.False(result.IsValid);
        Assert.Equal(FieldTypeErrorCodes.TypeConfigInvalid, result.ErrorCode);
    }

    [Fact]
    public void Decimal_InvalidTypeConfig_IsRejectedDuringValueValidation()
    {
        var result = Validate("decimal", "\"1.5\"", """{"precision":2,"scale":3}""");

        Assert.False(result.IsValid);
        Assert.Equal(FieldTypeErrorCodes.TypeConfigInvalid, result.ErrorCode);
    }

    [Fact]
    public void Decimal_38DigitString_IsAcceptedWithoutDecimalOrFloatingPointRounding()
    {
        const string config38Scale18 = """{"precision":38,"scale":18}""";
        const string config38Scale0 = """{"precision":38,"scale":0}""";

        Assert.True(Validate("decimal", "\"12345678901234567890.123456789012345678\"", config38Scale18).IsValid);
        Assert.True(Validate("decimal", "12345678901234567890.123456789012345678", config38Scale18).IsValid);
        AssertInvalidValue(Validate("decimal", "\"123456789012345678901.123456789012345678\"", config38Scale18));
        AssertInvalidValue(Validate("decimal", "\"12345678901234567890.1234567890123456789\"", config38Scale18));

        Assert.True(Validate("decimal", "\"99999999999999999999999999999999999999\"", config38Scale0).IsValid);
        AssertInvalidValue(Validate("decimal", "\"999999999999999999999999999999999999999\"", config38Scale0));
        AssertInvalidValue(Validate("decimal", "\"12345678901234567890123456789012345678.1\"", config38Scale0));
    }

    // ---------- boolean ----------

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public void Boolean_JsonBooleanValue_IsAccepted(string valueJson)
    {
        Assert.True(Validate("boolean", valueJson).IsValid);
    }

    [Theory]
    [InlineData("\"true\"")]
    [InlineData("\"false\"")]
    [InlineData("1")]
    [InlineData("0")]
    public void Boolean_NonBooleanValue_IsRejected(string valueJson)
    {
        AssertInvalidValue(Validate("boolean", valueJson));
    }

    // ---------- date ----------

    [Theory]
    [InlineData("\"2026-12-27\"")]
    [InlineData("\"2024-02-29\"")]
    [InlineData("\"2000-02-29\"")]
    [InlineData("\"1900-02-28\"")]
    public void Date_ValidValue_IsAccepted(string valueJson)
    {
        Assert.True(Validate("date", valueJson).IsValid);
    }

    [Theory]
    [InlineData("\"2023-02-29\"")]
    [InlineData("\"1900-02-29\"")]
    [InlineData("\"2026-13-01\"")]
    [InlineData("\"2026-00-10\"")]
    [InlineData("\"2026-01-32\"")]
    [InlineData("\"2026-1-1\"")]
    [InlineData("\"2026/01/01\"")]
    [InlineData("\"2026-01-01T00:00:00Z\"")]
    [InlineData("\" 2026-01-01\"")]
    [InlineData("\"2026-01-01\\n\"")]
    [InlineData("\"\"")]
    [InlineData("20260101")]
    public void Date_InvalidValue_IsRejected(string valueJson)
    {
        AssertInvalidValue(Validate("date", valueJson));
    }

    // ---------- datetime ----------

    [Theory]
    [InlineData("\"2026-01-01T00:00:00Z\"")]
    [InlineData("\"2026-01-01T23:59:59+08:00\"")]
    [InlineData("\"2026-01-01T12:30:45.123Z\"")]
    [InlineData("\"2026-01-01T12:30:45.1234567-05:00\"")]
    [InlineData("\"2024-02-29T00:00:00Z\"")]
    public void DateTime_ValidValue_IsAccepted(string valueJson)
    {
        var result = Validate("datetime", valueJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [InlineData("\"2026-01-01T00:00:00\"")]
    [InlineData("\"2026-01-01 00:00:00Z\"")]
    [InlineData("\"2026-02-30T00:00:00Z\"")]
    [InlineData("\"2026-13-01T00:00:00Z\"")]
    [InlineData("\"2026-01-01T24:00:00Z\"")]
    [InlineData("\"2026-01-01T00:60:00Z\"")]
    [InlineData("\"2026-01-01T00:00:00+15:00\"")]
    [InlineData("\"2026-01-01T00:00:00.12345678Z\"")]
    [InlineData("\"2026-01-01\"")]
    [InlineData("\"\"")]
    [InlineData("\"2026-01-01T00:00:00Z\\n\"")]
    [InlineData("123")]
    public void DateTime_InvalidValue_IsRejected(string valueJson)
    {
        AssertInvalidValue(Validate("datetime", valueJson));
    }

    // ---------- uuid ----------

    [Theory]
    [InlineData("\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\"")]
    [InlineData("\"3F2504E0-4F89-11D3-9A0C-0305E82C3301\"")]
    [InlineData("\"00000000-0000-0000-0000-000000000000\"")]
    public void Uuid_ValidValue_IsAccepted(string valueJson)
    {
        Assert.True(Validate("uuid", valueJson).IsValid);
    }

    [Theory]
    [InlineData("\"3f2504e04f8911d39a0c0305e82c3301\"")]
    [InlineData("\"{3f2504e0-4f89-11d3-9a0c-0305e82c3301}\"")]
    [InlineData("\"3f2504e0-4f89-11d3-9a0c-0305e82c330\"")]
    [InlineData("\"zzzzzzzz-zzzz-zzzz-zzzz-zzzzzzzzzzzz\"")]
    [InlineData("\"not-a-uuid\"")]
    [InlineData("\"\"")]
    [InlineData("\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\\n\"")]
    [InlineData("123")]
    public void Uuid_InvalidValue_IsRejected(string valueJson)
    {
        AssertInvalidValue(Validate("uuid", valueJson));
    }

    // ---------- phone ----------

    [Theory]
    [InlineData("\"13800138000\"")]
    [InlineData("\"+8613800138000\"")]
    [InlineData("\"+1-415-555-2671\"")]
    [InlineData("\"(010) 1234 5678\"")]
    [InlineData("\"123\"")]
    [InlineData("\"12345678901234567890\"")]
    public void Phone_ValidValue_IsAccepted(string valueJson)
    {
        Assert.True(Validate("phone", valueJson).IsValid);
    }

    [Theory]
    [InlineData("\"12\"")]
    [InlineData("\"123456789012345678901\"")]
    [InlineData("\"abc\"")]
    [InlineData("\"1380013800a\"")]
    [InlineData("\"+\"")]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("\"13800138000\\n\"")]
    [InlineData("13800138000")]
    public void Phone_InvalidValue_IsRejected(string valueJson)
    {
        AssertInvalidValue(Validate("phone", valueJson));
    }

    // ---------- email ----------

    [Theory]
    [InlineData("\"user@example.com\"")]
    [InlineData("\"first.last+tag@sub.example.co.uk\"")]
    [InlineData("\"a@b.co\"")]
    public void Email_ValidValue_IsAccepted(string valueJson)
    {
        Assert.True(Validate("email", valueJson).IsValid);
    }

    [Theory]
    [InlineData("\"user@localhost\"")]
    [InlineData("\"user@example\"")]
    [InlineData("\"user@@example.com\"")]
    [InlineData("\"@example.com\"")]
    [InlineData("\"user@.com\"")]
    [InlineData("\"user@example..com\"")]
    [InlineData("\".user@example.com\"")]
    [InlineData("\"user.@example.com\"")]
    [InlineData("\"user..name@example.com\"")]
    [InlineData("\"user name@example.com\"")]
    [InlineData("\"user@exam_ple.com\"")]
    [InlineData("\"user@-example.com\"")]
    [InlineData("\"user@example.c\"")]
    [InlineData("\"\"")]
    [InlineData("\"user@example.com\\n\"")]
    [InlineData("123")]
    public void Email_InvalidValue_IsRejected(string valueJson)
    {
        AssertInvalidValue(Validate("email", valueJson));
    }

    [Fact]
    public void Email_LengthBoundaries_AreEnforced()
    {
        var local64 = new string('a', 64) + "@example.com";
        var local65 = new string('a', 65) + "@example.com";
        var totalOver254 = new string('a', 64) + "@" + new string('b', 63) + "." + new string('c', 63) + "." + new string('d', 63) + ".com";

        Assert.True(Validate("email", $"\"{local64}\"").IsValid);
        AssertInvalidValue(Validate("email", $"\"{local65}\""));
        AssertInvalidValue(Validate("email", $"\"{totalOver254}\""));
    }

    // ---------- defined-only types ----------

    [Theory]
    [InlineData("file")]
    [InlineData("array")]
    [InlineData("object")]
    public void DefinedOnlyType_AcceptsAnyNonNullValue(string typeId)
    {
        var definition = FieldTypeTestSupport.Type(typeId);

        Assert.True(definition.IsDefinedOnly);
        Assert.True(definition.ValidateValue(FieldTypeTestSupport.Json("\"text\""), FieldTypeTestSupport.Context()).IsValid);
        Assert.True(definition.ValidateValue(FieldTypeTestSupport.Json("123"), FieldTypeTestSupport.Context()).IsValid);
        Assert.True(definition.ValidateValue(FieldTypeTestSupport.Json("true"), FieldTypeTestSupport.Context()).IsValid);
        Assert.True(definition.ValidateValue(FieldTypeTestSupport.Json("[]"), FieldTypeTestSupport.Context()).IsValid);
        Assert.True(definition.ValidateValue(FieldTypeTestSupport.Json("{}"), FieldTypeTestSupport.Context()).IsValid);
    }

    // ---------- null handling ----------

    [Theory]
    [MemberData(nameof(AllTypeIds))]
    public void NullValue_RequiredWithoutNullableConstraint_IsRejected(string typeId)
    {
        var result = FieldTypeTestSupport.Type(typeId).ValidateValue(
            FieldTypeTestSupport.Json("null"),
            FieldTypeTestSupport.Context(isRequired: true));

        AssertInvalidValue(result);
    }

    [Theory]
    [MemberData(nameof(AllTypeIds))]
    public void NullValue_RequiredWithNullableTrue_IsAccepted(string typeId)
    {
        var result = FieldTypeTestSupport.Type(typeId).ValidateValue(
            FieldTypeTestSupport.Json("null"),
            FieldTypeTestSupport.Context(constraints: FieldTypeTestSupport.Json("""{"nullable":true}"""), isRequired: true));

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [MemberData(nameof(AllTypeIds))]
    public void NullValue_RequiredWithNullableFalse_IsRejected(string typeId)
    {
        var result = FieldTypeTestSupport.Type(typeId).ValidateValue(
            FieldTypeTestSupport.Json("null"),
            FieldTypeTestSupport.Context(constraints: FieldTypeTestSupport.Json("""{"nullable":false}"""), isRequired: true));

        AssertInvalidValue(result);
    }

    [Theory]
    [MemberData(nameof(AllTypeIds))]
    public void NullValue_Optional_IsAccepted(string typeId)
    {
        var result = FieldTypeTestSupport.Type(typeId).ValidateValue(
            FieldTypeTestSupport.Json("null"),
            FieldTypeTestSupport.Context(isRequired: false));

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [MemberData(nameof(AllTypeIds))]
    public void NullValue_OptionalWithNullableFalse_IsAccepted(string typeId)
    {
        var result = FieldTypeTestSupport.Type(typeId).ValidateValue(
            FieldTypeTestSupport.Json("null"),
            FieldTypeTestSupport.Context(constraints: FieldTypeTestSupport.Json("""{"nullable":false}"""), isRequired: false));

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    private static FieldValueValidationResult Validate(string typeId, string valueJson, string? typeConfigJson = null)
    {
        JsonElement? typeConfig = typeConfigJson is null ? null : FieldTypeTestSupport.Json(typeConfigJson);
        return FieldTypeTestSupport.Type(typeId).ValidateValue(
            FieldTypeTestSupport.Json(valueJson),
            FieldTypeTestSupport.Context(typeConfig));
    }

    private static void AssertInvalidValue(FieldValueValidationResult result)
    {
        Assert.False(result.IsValid);
        Assert.Equal(FieldTypeErrorCodes.ValueInvalid, result.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }
}
