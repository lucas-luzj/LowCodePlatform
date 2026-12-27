using System.Text.Json;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.Domain.Values;
using LowCodePlatform.Definition.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessData.UnitTests.Validation;

public sealed class BusinessValueValidatorPatchSemanticsTests
{
    private const string PatchEntityJson = """
        [
          {
            "field_id": "name",
            "type": "string",
            "required": true,
            "constraints": { "min_length": 2, "max_length": 10 }
          },
          { "field_id": "note", "type": "string", "required": false },
          {
            "field_id": "status",
            "type": "enum",
            "required": false,
            "default": "draft",
            "type_config": { "values": ["draft", "submitted"] }
          }
        ]
        """;

    private const string ReadonlyEntityJson = """
        [
          { "field_id": "code", "type": "string", "required": true },
          {
            "field_id": "amount",
            "type": "money",
            "required": true,
            "readonly": true,
            "type_config": { "currency": "CNY", "precision": 18, "scale": 2, "rounding": "half_up" }
          }
        ]
        """;

    [Fact]
    public void Validate_Create_MissingRequiredField_ReturnsFieldRequired()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(PatchEntityJson);

        var result = validator.Validate(entity, ValidationFixture.Json("{}"), BusinessValidationMode.Create, out _);

        Assert.False(result.Valid);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(BusinessDataErrorCodes.FieldRequired, diagnostic.Code);
        Assert.Equal("data.name", diagnostic.Path);
        Assert.Equal("test_entity", diagnostic.DefinitionId);
    }

    [Fact]
    public void Validate_Create_MissingDefaultField_AppliesDefault()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(PatchEntityJson);

        var result = validator.Validate(entity, ValidationFixture.Json("""{ "name": "订单" }"""), BusinessValidationMode.Create, out var normalized);

        Assert.True(result.Valid);
        Assert.Equal("订单", normalized.GetProperty("name").GetString());
        Assert.Equal("draft", normalized.GetProperty("status").GetString());
        Assert.False(normalized.TryGetProperty("note", out _));
    }

    [Fact]
    public void Validate_Create_ExplicitNull_IsDistinguishedFromMissing()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(PatchEntityJson);

        var nullableResult = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "name": "订单", "note": null, "status": null }"""),
            BusinessValidationMode.Create,
            out var nullableNormalized);
        Assert.True(nullableResult.Valid);
        Assert.Equal(JsonValueKind.Null, nullableNormalized.GetProperty("note").ValueKind);
        Assert.Equal(JsonValueKind.Null, nullableNormalized.GetProperty("status").ValueKind);

        var requiredNullResult = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "name": null }"""),
            BusinessValidationMode.Create,
            out _);
        Assert.False(requiredNullResult.Valid);
        Assert.Equal(BusinessDataErrorCodes.FieldNullNotAllowed, ValidationFixture.CodeFor(requiredNullResult, "name"));
    }

    [Fact]
    public void Validate_Create_RequiredWithExplicitNullableConstraint_AllowsNullButNotMissing()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(
            """
            [
              { "field_id": "x", "type": "string", "required": true, "constraints": { "nullable": true } }
            ]
            """);

        var nullResult = validator.Validate(entity, ValidationFixture.Json("""{ "x": null }"""), BusinessValidationMode.Create, out var normalized);
        Assert.True(nullResult.Valid);
        Assert.Equal(JsonValueKind.Null, normalized.GetProperty("x").ValueKind);

        var missingResult = validator.Validate(entity, ValidationFixture.Json("{}"), BusinessValidationMode.Create, out _);
        Assert.False(missingResult.Valid);
        Assert.Equal(BusinessDataErrorCodes.FieldRequired, ValidationFixture.CodeFor(missingResult, "x"));
    }

    [Fact]
    public void Validate_Create_InvalidDefault_ReturnsFieldDefaultInvalid()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(
            """
            [
              {
                "field_id": "status",
                "type": "enum",
                "required": false,
                "default": "not-in-enum",
                "type_config": { "values": ["draft"] }
              }
            ]
            """);

        var result = validator.Validate(entity, ValidationFixture.Json("{}"), BusinessValidationMode.Create, out var normalized);

        Assert.False(result.Valid);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.FieldDefaultInvalid, diagnostic.Code);
        Assert.Equal("data.status", diagnostic.Path);
        Assert.False(normalized.TryGetProperty("status", out _));
    }

    [Fact]
    public void Validate_Update_MissingFieldsAreSkippedAndDefaultsAreNotReapplied()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(PatchEntityJson);

        var result = validator.Validate(entity, ValidationFixture.Json("""{ "note": "updated" }"""), BusinessValidationMode.Update, out var normalized);

        Assert.True(result.Valid);
        Assert.Equal("updated", normalized.GetProperty("note").GetString());
        Assert.False(normalized.TryGetProperty("name", out _));
        Assert.False(normalized.TryGetProperty("status", out _));
    }

    [Fact]
    public void Validate_Update_ExplicitNull_IsKeptForMergeOrRejectedWhenNotNullable()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(PatchEntityJson);

        var nullableResult = validator.Validate(entity, ValidationFixture.Json("""{ "note": null }"""), BusinessValidationMode.Update, out var normalized);
        Assert.True(nullableResult.Valid);
        Assert.Equal(JsonValueKind.Null, normalized.GetProperty("note").ValueKind);
        Assert.False(normalized.TryGetProperty("name", out _));

        var notNullableResult = validator.Validate(entity, ValidationFixture.Json("""{ "name": null }"""), BusinessValidationMode.Update, out _);
        Assert.False(notNullableResult.Valid);
        Assert.Equal(BusinessDataErrorCodes.FieldNullNotAllowed, ValidationFixture.CodeFor(notNullableResult, "name"));
    }

    [Fact]
    public void Validate_Create_AllowsInitialValueForReadonlyField_ButUpdateRejectsChanges()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(ReadonlyEntityJson);

        var createResult = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "code": "A1", "amount": { "amount": "10.00", "currency": "CNY" } }"""),
            BusinessValidationMode.Create,
            out var createdNormalized);
        Assert.True(createResult.Valid);
        Assert.Equal("10.00", createdNormalized.GetProperty("amount").GetProperty("amount").GetString());

        var createMissingReadonly = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "code": "A1" }"""),
            BusinessValidationMode.Create,
            out _);
        Assert.False(createMissingReadonly.Valid);
        Assert.Equal(BusinessDataErrorCodes.FieldRequired, ValidationFixture.CodeFor(createMissingReadonly, "amount"));

        var updateValue = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "amount": { "amount": "20.00", "currency": "CNY" } }"""),
            BusinessValidationMode.Update,
            out _);
        Assert.False(updateValue.Valid);
        Assert.Equal(BusinessDataErrorCodes.FieldReadOnly, ValidationFixture.CodeFor(updateValue, "amount"));

        var updateNull = validator.Validate(entity, ValidationFixture.Json("""{ "amount": null }"""), BusinessValidationMode.Update, out _);
        Assert.False(updateNull.Valid);
        Assert.Equal(BusinessDataErrorCodes.FieldReadOnly, ValidationFixture.CodeFor(updateNull, "amount"));

        var updateOther = validator.Validate(entity, ValidationFixture.Json("""{ "code": "A2" }"""), BusinessValidationMode.Update, out var updatedNormalized);
        Assert.True(updateOther.Valid);
        Assert.Equal("A2", updatedNormalized.GetProperty("code").GetString());
        Assert.False(updatedNormalized.TryGetProperty("amount", out _));
    }

    [Fact]
    public void Validate_SystemFieldsAndUnknownFields_AreRejected()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(PatchEntityJson);
        var data = ValidationFixture.Json(
            """
            {
              "name": "订单",
              "created_by": "00000000-0000-0000-0000-000000000001",
              "version": 1,
              "ghost": "x"
            }
            """);

        var result = validator.Validate(entity, data, BusinessValidationMode.Create, out _);

        Assert.False(result.Valid);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessDataErrorCodes.SystemFieldWriteForbidden && diagnostic.Path == "data.created_by");
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessDataErrorCodes.SystemFieldWriteForbidden && diagnostic.Path == "data.version");
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessDataErrorCodes.UnknownField && diagnostic.Path == "data.ghost");
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Path == "data.name");
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("null")]
    [InlineData("123")]
    public void Validate_NonObjectData_ReturnsFieldValueInvalid(string rawData)
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(PatchEntityJson);

        var result = validator.Validate(entity, ValidationFixture.Json(rawData), BusinessValidationMode.Create, out var normalized);

        Assert.False(result.Valid);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(BusinessDataErrorCodes.FieldValueInvalid, diagnostic.Code);
        Assert.Equal("data", diagnostic.Path);
        Assert.Equal(JsonValueKind.Object, normalized.ValueKind);
    }

    [Fact]
    public void Validate_StringConstraints_EnforceLengthAndPattern()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(
            """
            [
              { "field_id": "name", "type": "string", "required": true, "constraints": { "min_length": 2, "max_length": 5 } },
              { "field_id": "code", "type": "string", "required": true, "constraints": { "pattern": "^[A-Z]{2}-[0-9]{3}$" } }
            ]
            """);

        var valid = validator.Validate(entity, ValidationFixture.Json("""{ "name": "订单", "code": "AB-123" }"""), BusinessValidationMode.Create, out _);
        Assert.True(valid.Valid);

        var tooShort = validator.Validate(entity, ValidationFixture.Json("""{ "name": "单", "code": "AB-123" }"""), BusinessValidationMode.Create, out _);
        Assert.Equal(BusinessDataErrorCodes.FieldValueOutOfRange, ValidationFixture.CodeFor(tooShort, "name"));

        var tooLong = validator.Validate(entity, ValidationFixture.Json("""{ "name": "订单编号超长文本", "code": "AB-123" }"""), BusinessValidationMode.Create, out _);
        Assert.Equal(BusinessDataErrorCodes.FieldValueOutOfRange, ValidationFixture.CodeFor(tooLong, "name"));

        var badPattern = validator.Validate(entity, ValidationFixture.Json("""{ "name": "订单", "code": "ab-123" }"""), BusinessValidationMode.Create, out _);
        Assert.Equal(BusinessDataErrorCodes.FieldFormatInvalid, ValidationFixture.CodeFor(badPattern, "code"));
    }

    [Fact]
    public void Validate_NumericAndDateRangeConstraints_AreEnforced()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(
            """
            [
              { "field_id": "n", "type": "integer", "required": true, "constraints": { "min": 1, "max": 10 } },
              {
                "field_id": "d",
                "type": "decimal",
                "required": true,
                "type_config": { "precision": 10, "scale": 2 },
                "constraints": { "min": "0.01", "max": "99.99" }
              },
              { "field_id": "day", "type": "date", "required": true, "constraints": { "min": "2026-01-01", "max": "2026-12-31" } }
            ]
            """);

        var valid = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "n": 5, "d": "99.99", "day": "2026-06-01" }"""),
            BusinessValidationMode.Create,
            out _);
        Assert.True(valid.Valid);

        var nTooLow = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "n": 0, "d": "10.00", "day": "2026-06-01" }"""),
            BusinessValidationMode.Create,
            out _);
        Assert.Equal(BusinessDataErrorCodes.FieldValueOutOfRange, ValidationFixture.CodeFor(nTooLow, "n"));

        var nTooHigh = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "n": 11, "d": "10.00", "day": "2026-06-01" }"""),
            BusinessValidationMode.Create,
            out _);
        Assert.Equal(BusinessDataErrorCodes.FieldValueOutOfRange, ValidationFixture.CodeFor(nTooHigh, "n"));

        var dTooLow = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "n": 5, "d": "0.00", "day": "2026-06-01" }"""),
            BusinessValidationMode.Create,
            out _);
        Assert.Equal(BusinessDataErrorCodes.FieldValueOutOfRange, ValidationFixture.CodeFor(dTooLow, "d"));

        var dTooHigh = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "n": 5, "d": "100.00", "day": "2026-06-01" }"""),
            BusinessValidationMode.Create,
            out _);
        Assert.Equal(BusinessDataErrorCodes.FieldValueOutOfRange, ValidationFixture.CodeFor(dTooHigh, "d"));

        var dayTooEarly = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "n": 5, "d": "10.00", "day": "2025-12-31" }"""),
            BusinessValidationMode.Create,
            out _);
        Assert.Equal(BusinessDataErrorCodes.FieldValueOutOfRange, ValidationFixture.CodeFor(dayTooEarly, "day"));
    }

    [Fact]
    public void Validate_HighPrecisionDecimalMoneyQuantity_KeepStringPrecisionThroughConstraints()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(
            """
            [
              {
                "field_id": "dec",
                "type": "decimal",
                "required": true,
                "type_config": { "precision": 38, "scale": 12 },
                "constraints": { "min": "0", "max": "99999999999999999999999999.999999999999" }
              }
            ]
            """);

        var result = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "dec": "99999999999999999999999999.999999999999" }"""),
            BusinessValidationMode.Create,
            out var normalized);

        Assert.True(result.Valid);
        Assert.Equal("99999999999999999999999999.999999999999", normalized.GetProperty("dec").GetString());
    }

    [Fact]
    public void Validate_ChineseTextAndArrayOrder_RoundTripUnchanged()
    {
        var validator = ValidationFixture.CreateValidator();
        var entity = ValidationFixture.Entity(
            """
            [
              { "field_id": "title", "type": "string", "required": true },
              { "field_id": "tags", "type": "array", "required": true }
            ]
            """);

        var result = validator.Validate(
            entity,
            ValidationFixture.Json("""{ "title": "中文标题：销售订单", "tags": ["乙", "甲", "丙"] }"""),
            BusinessValidationMode.Create,
            out var normalized);

        Assert.True(result.Valid);
        Assert.Equal("中文标题：销售订单", normalized.GetProperty("title").GetString());
        Assert.Equal(
            ["乙", "甲", "丙"],
            normalized.GetProperty("tags").EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray());
    }

    [Fact]
    public void PatchFieldExtractor_DistinguishesMissingNullAndValue()
    {
        var patch = PatchFieldExtractor.Extract(ValidationFixture.Json("""{ "a": null, "b": 1, "c": "text" }"""));

        Assert.False(patch.ContainsKey("missing"));
        Assert.Equal(PatchFieldState.Null, patch["a"].State);
        Assert.Equal(PatchFieldState.Value, patch["b"].State);
        Assert.Equal(1, patch["b"].Value.GetInt32());
        Assert.Equal(PatchFieldState.Value, patch["c"].State);
        Assert.Equal("text", patch["c"].Value.GetString());
    }

    [Fact]
    public void BusinessValueNormalizer_KeepsDateAndDateTimeSemanticsSeparate()
    {
        var date = ValidationFixture.Json("\"2026-12-27\"");
        var dateTime = ValidationFixture.Json("\"2026-12-27T10:00:00+08:00\"");

        Assert.True(BusinessValueNormalizer.TryNormalize("date", date, out var normalizedDate, out _));
        Assert.True(BusinessValueNormalizer.TryNormalize("datetime", dateTime, out var normalizedDateTime, out _));
        Assert.Equal("2026-12-27", normalizedDate.GetString());
        Assert.Equal("2026-12-27T10:00:00+08:00", normalizedDateTime.GetString());
        Assert.False(BusinessValueNormalizer.TryNormalize("date", dateTime, out _, out _));
        Assert.False(BusinessValueNormalizer.TryNormalize("datetime", date, out _, out _));
    }

    [Fact]
    public void BusinessValueNormalizer_NormalizesMoneyAndQuantityDecimalStrings()
    {
        Assert.True(BusinessValueNormalizer.TryNormalize(
            "money",
            ValidationFixture.Json("""{ "amount": 12.5, "currency": "CNY" }"""),
            out var money,
            out _));
        Assert.Equal("12.5", money.GetProperty("amount").GetString());
        Assert.Equal("CNY", money.GetProperty("currency").GetString());

        Assert.True(BusinessValueNormalizer.TryNormalize(
            "quantity",
            ValidationFixture.Json("""{ "value": "12.5000" }"""),
            out var quantity,
            out _));
        Assert.Equal("12.5000", quantity.GetProperty("value").GetString());
        Assert.False(quantity.TryGetProperty("unit", out _));
    }
}
