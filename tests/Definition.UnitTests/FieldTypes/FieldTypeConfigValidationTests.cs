using LowCodePlatform.Definition.Domain.FieldTypes;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.FieldTypes;

public sealed class FieldTypeConfigValidationTests
{
    // ---------- money ----------

    [Theory]
    [InlineData("""{"currency":"CNY","precision":18,"scale":2,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"USD","precision":1,"scale":0,"rounding":"half_even"}""")]
    [InlineData("""{"currency":"EUR","precision":38,"scale":10,"rounding":"floor"}""")]
    [InlineData("""{"currency":"JPY","precision":10,"scale":10,"rounding":"ceiling"}""")]
    [InlineData("""{"currency":"CNY","precision":18,"scale":2,"rounding":"truncate"}""")]
    public void Money_ValidTypeConfig_IsAccepted(string configJson)
    {
        var result = ValidateConfig("money", configJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [InlineData("""{"precision":18,"scale":2,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNY","scale":2,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNY","precision":18,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNY","precision":18,"scale":2}""")]
    [InlineData("""{"currency":"cny","precision":18,"scale":2,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CN","precision":18,"scale":2,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNYY","precision":18,"scale":2,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"C1Y","precision":18,"scale":2,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNY","precision":0,"scale":0,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNY","precision":39,"scale":2,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNY","precision":18,"scale":-1,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNY","precision":18,"scale":11,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNY","precision":2,"scale":3,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNY","precision":18,"scale":2,"rounding":"bankers"}""")]
    [InlineData("""{"currency":"CNY","precision":18.5,"scale":2,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNY","precision":"18","scale":2,"rounding":"half_up"}""")]
    [InlineData("""{"currency":"CNY","precision":18,"scale":2,"rounding":"half_up","extra":true}""")]
    public void Money_InvalidTypeConfig_IsRejected(string configJson)
    {
        var result = ValidateConfig("money", configJson);

        AssertConfigInvalid(result);
    }

    [Fact]
    public void Money_NullTypeConfig_IsRejected()
    {
        AssertConfigInvalid(FieldTypeTestSupport.Type("money").ValidateTypeConfig(null));
    }

    // ---------- quantity ----------

    [Theory]
    [InlineData("""{"precision":18,"scale":4,"unit":"件"}""")]
    [InlineData("""{"precision":1,"scale":0,"unit":"kg"}""")]
    [InlineData("""{"precision":38,"scale":10,"unit":"01234567890123456789012345678901"}""")]
    public void Quantity_ValidTypeConfig_IsAccepted(string configJson)
    {
        var result = ValidateConfig("quantity", configJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [InlineData("""{"precision":18,"scale":4}""")]
    [InlineData("""{"precision":18,"scale":4,"unit":""}""")]
    [InlineData("""{"precision":18,"scale":4,"unit":"012345678901234567890123456789012"}""")]
    [InlineData("""{"precision":18,"scale":4,"unit":12}""")]
    [InlineData("""{"precision":0,"scale":0,"unit":"件"}""")]
    [InlineData("""{"precision":39,"scale":0,"unit":"件"}""")]
    [InlineData("""{"precision":18,"scale":11,"unit":"件"}""")]
    [InlineData("""{"precision":4,"scale":5,"unit":"件"}""")]
    [InlineData("""{"precision":18,"scale":4,"unit":"件","extra":1}""")]
    public void Quantity_InvalidTypeConfig_IsRejected(string configJson)
    {
        var result = ValidateConfig("quantity", configJson);

        AssertConfigInvalid(result);
    }

    [Fact]
    public void Quantity_NullTypeConfig_IsRejected()
    {
        AssertConfigInvalid(FieldTypeTestSupport.Type("quantity").ValidateTypeConfig(null));
    }

    // ---------- reference ----------

    [Theory]
    [InlineData("""{"target_entity_id":"customer"}""")]
    [InlineData("""{"target_entity_id":"sales_order_item"}""")]
    [InlineData("""{"target_entity_id":"a"}""")]
    [InlineData("""{"target_entity_id":"product2"}""")]
    public void Reference_ValidTypeConfig_IsAccepted(string configJson)
    {
        var result = ValidateConfig("reference", configJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Fact]
    public void Reference_TargetEntityIdAtMaxLength150_IsAccepted()
    {
        var maxLengthId = "a" + new string('b', 149);

        var result = ValidateConfig("reference", $$"""{"target_entity_id":"{{maxLengthId}}"}""");

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"target_entity_id":""}""")]
    [InlineData("""{"target_entity_id":"Customer"}""")]
    [InlineData("""{"target_entity_id":"1customer"}""")]
    [InlineData("""{"target_entity_id":"customer-id"}""")]
    [InlineData("""{"target_entity_id":"customer id"}""")]
    [InlineData("""{"target_entity_id":"_customer"}""")]
    [InlineData("""{"target_entity_id":123}""")]
    [InlineData("""{"target_entity_id":"customer","extra":true}""")]
    public void Reference_InvalidTypeConfig_IsRejected(string configJson)
    {
        var result = ValidateConfig("reference", configJson);

        AssertConfigInvalid(result);
    }

    [Fact]
    public void Reference_TargetEntityIdLongerThan150_IsRejected()
    {
        var tooLongId = "a" + new string('b', 150);

        var result = ValidateConfig("reference", $$"""{"target_entity_id":"{{tooLongId}}"}""");

        AssertConfigInvalid(result);
    }

    [Fact]
    public void Reference_NullTypeConfig_IsRejected()
    {
        AssertConfigInvalid(FieldTypeTestSupport.Type("reference").ValidateTypeConfig(null));
    }

    // ---------- enum ----------

    [Theory]
    [InlineData("""{"values":["draft","submitted","approved","rejected","cancelled"]}""")]
    [InlineData("""{"values":["a"]}""")]
    [InlineData("""{"values":["a","A"]}""")]
    public void Enum_ValidTypeConfig_IsAccepted(string configJson)
    {
        var result = ValidateConfig("enum", configJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"values":[]}""")]
    [InlineData("""{"values":["draft","draft"]}""")]
    [InlineData("""{"values":["draft",1]}""")]
    [InlineData("""{"values":["draft",""]}""")]
    [InlineData("""{"values":"draft"}""")]
    [InlineData("""{"values":null}""")]
    [InlineData("""{"values":["draft"],"extra":true}""")]
    public void Enum_InvalidTypeConfig_IsRejected(string configJson)
    {
        var result = ValidateConfig("enum", configJson);

        AssertConfigInvalid(result);
    }

    [Fact]
    public void Enum_NullTypeConfig_IsRejected()
    {
        AssertConfigInvalid(FieldTypeTestSupport.Type("enum").ValidateTypeConfig(null));
    }

    // ---------- decimal ----------

    [Theory]
    [InlineData("""{"precision":8,"scale":4}""")]
    [InlineData("""{"precision":38,"scale":18}""")]
    [InlineData("""{"precision":1,"scale":0}""")]
    [InlineData("""{"precision":1,"scale":1}""")]
    [InlineData("""{"precision":18,"scale":10}""")]
    public void Decimal_ValidTypeConfig_IsAccepted(string configJson)
    {
        var result = ValidateConfig("decimal", configJson);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"precision":8}""")]
    [InlineData("""{"scale":4}""")]
    [InlineData("""{"precision":0,"scale":0}""")]
    [InlineData("""{"precision":39,"scale":0}""")]
    [InlineData("""{"precision":38,"scale":19}""")]
    [InlineData("""{"precision":2,"scale":3}""")]
    [InlineData("""{"precision":8.5,"scale":4}""")]
    [InlineData("""{"precision":"8","scale":4}""")]
    [InlineData("""{"precision":8,"scale":4,"extra":true}""")]
    public void Decimal_InvalidTypeConfig_IsRejected(string configJson)
    {
        var result = ValidateConfig("decimal", configJson);

        AssertConfigInvalid(result);
    }

    [Fact]
    public void Decimal_NullTypeConfig_IsRejected()
    {
        AssertConfigInvalid(FieldTypeTestSupport.Type("decimal").ValidateTypeConfig(null));
    }

    // ---------- non-config types ----------

    [Theory]
    [InlineData("string")]
    [InlineData("integer")]
    [InlineData("boolean")]
    [InlineData("date")]
    [InlineData("datetime")]
    [InlineData("uuid")]
    [InlineData("phone")]
    [InlineData("email")]
    [InlineData("file")]
    [InlineData("array")]
    [InlineData("object")]
    public void NonConfigType_NullOrObjectTypeConfig_IsAccepted(string typeId)
    {
        var definition = FieldTypeTestSupport.Type(typeId);

        var nullResult = definition.ValidateTypeConfig(null);
        var objectResult = definition.ValidateTypeConfig(FieldTypeTestSupport.Json("""{"anything":true}"""));

        Assert.True(nullResult.IsValid, nullResult.ErrorMessage);
        Assert.True(objectResult.IsValid, objectResult.ErrorMessage);
    }

    [Theory]
    [InlineData("string")]
    [InlineData("integer")]
    [InlineData("boolean")]
    [InlineData("date")]
    [InlineData("datetime")]
    [InlineData("uuid")]
    [InlineData("phone")]
    [InlineData("email")]
    [InlineData("file")]
    [InlineData("array")]
    [InlineData("object")]
    public void NonConfigType_NonObjectTypeConfig_IsRejected(string typeId)
    {
        var definition = FieldTypeTestSupport.Type(typeId);

        AssertConfigInvalid(definition.ValidateTypeConfig(FieldTypeTestSupport.Json("""["not","an","object"]""")));
        AssertConfigInvalid(definition.ValidateTypeConfig(FieldTypeTestSupport.Json("\"not-an-object\"")));
    }

    [Theory]
    [InlineData("money")]
    [InlineData("quantity")]
    [InlineData("reference")]
    [InlineData("enum")]
    [InlineData("decimal")]
    public void ConfigRequiredType_NonObjectTypeConfig_IsRejected(string typeId)
    {
        var definition = FieldTypeTestSupport.Type(typeId);

        AssertConfigInvalid(definition.ValidateTypeConfig(FieldTypeTestSupport.Json("""["not","an","object"]""")));
        AssertConfigInvalid(definition.ValidateTypeConfig(FieldTypeTestSupport.Json("\"not-an-object\"")));
    }

    private static FieldValueValidationResult ValidateConfig(string typeId, string configJson) =>
        FieldTypeTestSupport.Type(typeId).ValidateTypeConfig(FieldTypeTestSupport.Json(configJson));

    private static void AssertConfigInvalid(FieldValueValidationResult result)
    {
        Assert.False(result.IsValid);
        Assert.Equal(FieldTypeErrorCodes.TypeConfigInvalid, result.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }
}
