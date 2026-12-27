using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessData.UnitTests.Validation;

public sealed class BusinessValueValidatorFieldTypeTests
{
    private const string ScalarFieldsJson = """
        [
          { "field_id": "s", "type": "string", "required": true },
          { "field_id": "i", "type": "integer", "required": true },
          { "field_id": "b", "type": "boolean", "required": true },
          { "field_id": "u", "type": "uuid", "required": true },
          { "field_id": "d", "type": "date", "required": true },
          { "field_id": "dt", "type": "datetime", "required": true },
          { "field_id": "ph", "type": "phone", "required": true },
          { "field_id": "em", "type": "email", "required": true },
          { "field_id": "en", "type": "enum", "required": true, "type_config": { "values": ["draft", "submitted"] } },
          { "field_id": "ref", "type": "reference", "required": true, "type_config": { "target_entity_id": "customer" } }
        ]
        """;

    private const string ValidScalarData = """
        {
          "s": "hello",
          "i": 42,
          "b": true,
          "u": "00000000-0000-0000-0000-000000000001",
          "d": "2026-12-27",
          "dt": "2026-12-27T10:00:00Z",
          "ph": "13800000000",
          "em": "user@example.com",
          "en": "draft",
          "ref": "00000000-0000-0000-0000-000000000002"
        }
        """;

    private const string NumericFieldsJson = """
        [
          {
            "field_id": "dec",
            "type": "decimal",
            "required": true,
            "type_config": { "precision": 38, "scale": 10 }
          },
          {
            "field_id": "money",
            "type": "money",
            "required": true,
            "type_config": { "currency": "CNY", "precision": 18, "scale": 2, "rounding": "half_up" }
          },
          {
            "field_id": "qty",
            "type": "quantity",
            "required": true,
            "type_config": { "precision": 18, "scale": 4, "unit": "件" }
          }
        ]
        """;

    private const string ValidNumericData = """
        {
          "dec": "1234567890123456789012345678.1234567890",
          "money": { "amount": "1250.50", "currency": "CNY" },
          "qty": { "value": "12.5000", "unit": "件" }
        }
        """;

    private const string ExtendedFieldsJson = """
        [
          { "field_id": "f", "type": "file", "required": true },
          { "field_id": "arr", "type": "array", "required": true },
          { "field_id": "obj", "type": "object", "required": true }
        ]
        """;

    private const string ValidExtendedData = """
        {
          "f": {
            "file_id": "00000000-0000-0000-0000-000000000002",
            "file_name": "contract.pdf",
            "media_type": "application/pdf",
            "size": 102400
          },
          "arr": [3, 1, 2],
          "obj": { "a": 1, "b": "中文" }
        }
        """;

    [Fact]
    public void Validate_ScalarTypes_AcceptValidValues()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(ScalarFieldsJson);

        var result = validator.Validate(entity, ValidationFixture.Json(ValidScalarData), BusinessValidationMode.Create, out var normalized);

        Assert.True(result.Valid, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.Equal("hello", normalized.GetProperty("s").GetString());
        Assert.Equal(42, normalized.GetProperty("i").GetInt32());
        Assert.True(normalized.GetProperty("b").GetBoolean());
        Assert.Equal("draft", normalized.GetProperty("en").GetString());
        Assert.Equal("2026-12-27", normalized.GetProperty("d").GetString());
        Assert.Equal("2026-12-27T10:00:00Z", normalized.GetProperty("dt").GetString());
    }

    [Theory]
    [InlineData("s", "123")]
    [InlineData("s", "true")]
    [InlineData("i", "1.5")]
    [InlineData("i", "\"42\"")]
    [InlineData("b", "\"true\"")]
    [InlineData("b", "1")]
    [InlineData("u", "\"not-a-uuid\"")]
    [InlineData("d", "\"2026-02-30\"")]
    [InlineData("d", "\"2026-12-27T00:00:00Z\"")]
    [InlineData("dt", "\"2026-12-27\"")]
    [InlineData("dt", "\"2026-12-27T10:00:00\"")]
    [InlineData("ph", "\"abc\"")]
    [InlineData("em", "\"a@b\"")]
    [InlineData("en", "\"unknown\"")]
    [InlineData("en", "1")]
    [InlineData("ref", "123")]
    [InlineData("ref", "\"   \"")]
    public void Validate_ScalarTypes_RejectInvalidValues(string fieldId, string rawValueJson)
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(ScalarFieldsJson);
        var data = ValidationFixture.WithProperty(ValidationFixture.Json(ValidScalarData), fieldId, rawValueJson);

        var result = validator.Validate(entity, data, BusinessValidationMode.Create, out _);

        Assert.False(result.Valid);
        Assert.Equal(BusinessDataErrorCodes.FieldValueInvalid, ValidationFixture.CodeFor(result, fieldId));
    }

    [Fact]
    public void Validate_DecimalMoneyQuantity_NormalizeValuesWithoutPrecisionLoss()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(NumericFieldsJson);

        var result = validator.Validate(entity, ValidationFixture.Json(ValidNumericData), BusinessValidationMode.Create, out var normalized);

        Assert.True(result.Valid, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.Equal("1234567890123456789012345678.1234567890", normalized.GetProperty("dec").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.String, normalized.GetProperty("money").GetProperty("amount").ValueKind);
        Assert.Equal("1250.50", normalized.GetProperty("money").GetProperty("amount").GetString());
        Assert.Equal("CNY", normalized.GetProperty("money").GetProperty("currency").GetString());
        Assert.Equal("12.5000", normalized.GetProperty("qty").GetProperty("value").GetString());
        Assert.Equal("件", normalized.GetProperty("qty").GetProperty("unit").GetString());
    }

    [Fact]
    public void Validate_DecimalAndMoneyNumberLiterals_AreConvertedToCanonicalStrings()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(NumericFieldsJson);
        var data = ValidationFixture.Json(
            """
            {
              "dec": 12.5,
              "money": { "amount": 1250.5 },
              "qty": { "value": 12.5 }
            }
            """);

        var result = validator.Validate(entity, data, BusinessValidationMode.Create, out var normalized);

        Assert.True(result.Valid, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.Equal("12.5", normalized.GetProperty("dec").GetString());
        Assert.Equal("1250.5", normalized.GetProperty("money").GetProperty("amount").GetString());
        Assert.Equal("12.5", normalized.GetProperty("qty").GetProperty("value").GetString());
    }

    [Theory]
    [InlineData("dec", "\"1e3\"")]
    [InlineData("dec", "\"NaN\"")]
    [InlineData("dec", "\"Infinity\"")]
    [InlineData("dec", "\"12.34567890123\"")]
    [InlineData("dec", "\"12345678901234567890123456789.1234567890\"")]
    [InlineData("dec", "\"012.50\"")]
    [InlineData("money", "{ \"amount\": \"1250.50\", \"currency\": \"USD\" }")]
    [InlineData("money", "{ \"amount\": \"1250.505\", \"currency\": \"CNY\" }")]
    [InlineData("money", "{ \"currency\": \"CNY\" }")]
    [InlineData("money", "{ \"amount\": \"10.00\", \"currency\": \"CNY\", \"extra\": 1 }")]
    [InlineData("qty", "{ \"value\": \"12.5000\", \"unit\": \"kg\" }")]
    [InlineData("qty", "{ \"value\": \"12.12345\", \"unit\": \"件\" }")]
    [InlineData("qty", "{ \"unit\": \"件\" }")]
    public void Validate_DecimalMoneyQuantity_RejectInvalidValues(string fieldId, string rawValueJson)
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(NumericFieldsJson);
        var data = ValidationFixture.WithProperty(ValidationFixture.Json(ValidNumericData), fieldId, rawValueJson);

        var result = validator.Validate(entity, data, BusinessValidationMode.Create, out _);

        Assert.False(result.Valid);
        Assert.Equal(BusinessDataErrorCodes.FieldValueInvalid, ValidationFixture.CodeFor(result, fieldId));
    }

    [Fact]
    public void Validate_FileArrayObject_AcceptValidValuesAndPreserveArrayOrder()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(ExtendedFieldsJson);

        var result = validator.Validate(entity, ValidationFixture.Json(ValidExtendedData), BusinessValidationMode.Create, out var normalized);

        Assert.True(result.Valid, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.Equal("contract.pdf", normalized.GetProperty("f").GetProperty("file_name").GetString());
        Assert.Equal([3, 1, 2], normalized.GetProperty("arr").EnumerateArray().Select(item => item.GetInt32()).ToArray());
        Assert.Equal("中文", normalized.GetProperty("obj").GetProperty("b").GetString());
    }

    [Theory]
    [InlineData("f", "{ \"file_id\": \"00000000-0000-0000-0000-000000000002\", \"file_name\": \"contract.pdf\", \"media_type\": \"application/pdf\", \"size\": 102400, \"owner_id\": \"00000000-0000-0000-0000-000000000001\" }")]
    [InlineData("f", "{ \"file_id\": \"not-a-uuid\", \"file_name\": \"contract.pdf\", \"media_type\": \"application/pdf\", \"size\": 1 }")]
    [InlineData("f", "{ \"file_id\": \"00000000-0000-0000-0000-000000000002\", \"file_name\": \"\", \"media_type\": \"application/pdf\", \"size\": 1 }")]
    [InlineData("f", "{ \"file_id\": \"00000000-0000-0000-0000-000000000002\", \"file_name\": \"contract.pdf\", \"size\": 1 }")]
    [InlineData("f", "{ \"file_id\": \"00000000-0000-0000-0000-000000000002\", \"file_name\": \"contract.pdf\", \"media_type\": \"application/pdf\", \"size\": -1 }")]
    [InlineData("f", "{ \"file_id\": \"00000000-0000-0000-0000-000000000002\", \"file_name\": \"contract.pdf\", \"media_type\": \"application/pdf\", \"size\": 1.5 }")]
    [InlineData("f", "\"file-id\"")]
    [InlineData("arr", "{}")]
    [InlineData("obj", "[]")]
    public void Validate_FileArrayObject_RejectInvalidValues(string fieldId, string rawValueJson)
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(ExtendedFieldsJson);
        var data = ValidationFixture.WithProperty(ValidationFixture.Json(ValidExtendedData), fieldId, rawValueJson);

        var result = validator.Validate(entity, data, BusinessValidationMode.Create, out _);

        Assert.False(result.Valid);
        Assert.Equal(BusinessDataErrorCodes.FieldValueInvalid, ValidationFixture.CodeFor(result, fieldId));
    }

    [Fact]
    public void Validate_SalesDemoSalesOrderItem_AcceptsRealisticPayload()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.LoadSalesDemoEntity("sales_order_item", "sales-order-item.json");
        var data = ValidationFixture.Json(
            """
            {
              "sales_order_id": "00000000-0000-0000-0000-000000000010",
              "product_id": "00000000-0000-0000-0000-000000000020",
              "quantity": { "value": "2.0000", "unit": "件" },
              "unit_price": { "amount": "99.90", "currency": "CNY" },
              "discount": "0.9500",
              "item_amount": { "amount": "189.81", "currency": "CNY" }
            }
            """);

        var result = validator.Validate(entity, data, BusinessValidationMode.Create, out var normalized);

        Assert.True(result.Valid, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.Equal("0.9500", normalized.GetProperty("discount").GetString());
        Assert.Equal("2.0000", normalized.GetProperty("quantity").GetProperty("value").GetString());
        Assert.Equal("189.81", normalized.GetProperty("item_amount").GetProperty("amount").GetString());
    }
}
