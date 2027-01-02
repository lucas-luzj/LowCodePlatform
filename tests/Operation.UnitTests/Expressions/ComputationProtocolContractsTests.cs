using System.Text.Json;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Evaluation;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Expressions;

public sealed class ComputationProtocolContractsTests
{
    [Fact]
    public void Serialize_Money_UsesTaggedUnionAndDecimalString()
    {
        ComputationResultValue value = new ComputationResultValue.MoneyValue("128.50", "USD");

        var json = JsonSerializer.Serialize(value);

        using var document = JsonDocument.Parse(json);
        Assert.Equal("money", document.RootElement.GetProperty("value_type").GetString());
        Assert.Equal("128.50", document.RootElement.GetProperty("amount").GetString());
        Assert.Equal("USD", document.RootElement.GetProperty("currency").GetString());
        Assert.False(document.RootElement.TryGetProperty("value", out _));
    }

    [Fact]
    public void Serialize_Quantity_UsesTaggedUnionAndStableUnit()
    {
        ComputationResultValue value = new ComputationResultValue.QuantityValue("12.500", "kg");

        var json = JsonSerializer.Serialize(value);
        var roundTrip = JsonSerializer.Deserialize<ComputationResultValue>(json);

        Assert.Equal(value, roundTrip);
    }

    [Fact]
    public void SerializeExpressionValue_PreservesMoneyQuantityAndDecimalTypes()
    {
        var money = ComputationResultValue.FromExpressionValue(new ExpressionValue.MoneyValue(128.50m, "USD"));
        var quantity = ComputationResultValue.FromExpressionValue(new ExpressionValue.QuantityValue(12.500m, "kg"));
        var number = ComputationResultValue.FromExpressionValue(new ExpressionValue.DecimalValue(1.2300m));

        Assert.Equal(new ComputationResultValue.MoneyValue("128.50", "USD"), money);
        Assert.Equal(new ComputationResultValue.QuantityValue("12.500", "kg"), quantity);
        Assert.IsType<ComputationResultValue.DecimalValue>(number);
        Assert.Equal("1.2300", Assert.IsType<ComputationResultValue.DecimalValue>(number).Value);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"value_type":"money","value":"12.50"}""")]
    [InlineData("""{"value_type":"money","amount":"12.50"}""")]
    [InlineData("""{"value_type":"money","amount":"12.50","currency":"US"}""")]
    [InlineData("""{"value_type":"quantity","value":"12.5","unit":"KG"}""")]
    [InlineData("""{"value_type":"datetime","value":"2027-01-02T03:04:05"}""")]
    [InlineData("""{"value_type":"decimal","value":12.5}""")]
    [InlineData("""{"value_type":"decimal","value":"01.25"}""")]
    [InlineData("""{"value_type":"decimal","value":"-0"}""")]
    [InlineData("""{"value_type":"binary","value":"101"}""")]
    [InlineData("""{"value_type":"null","value":null}""")]
    [InlineData("""{"value_type":"string","value":"ok","extra":true}""")]
    [InlineData("""{"value_type":"string","value":"first","value":"second"}""")]
    public void Deserialize_RejectsInvalidOrAmbiguousTaggedValues(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ComputationResultValue>(json));
    }

    [Fact]
    public void Serialize_RejectsInvalidMoneyAndQuantityPayloads()
    {
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Serialize<ComputationResultValue>(
                new ComputationResultValue.MoneyValue("1.00", "US")));
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Serialize<ComputationResultValue>(
                new ComputationResultValue.QuantityValue("1.00", "KG")));
    }

    [Fact]
    public void Serialize_ComputationResult_UsesTaggedValueContract()
    {
        var result = new ComputationResult(
            "order_total",
            Computed: true,
            Masked: false,
            Value: new ComputationResultValue.MoneyValue("128.50", "USD"),
            DefinitionVersion: 3,
            EngineSemanticVersion: "2.0.0");

        var json = JsonSerializer.Serialize(result);
        using var document = JsonDocument.Parse(json);
        Assert.Equal("1.1.0", document.RootElement.GetProperty("protocol_version").GetString());
        Assert.Equal("money", document.RootElement.GetProperty("value").GetProperty("value_type").GetString());
        Assert.Equal("128.50", document.RootElement.GetProperty("value").GetProperty("amount").GetString());
    }

    [Fact]
    public void EngineResultSerializer_EmitsTypedMoneyAndProtocolVersion()
    {
        var json = ComputedFieldV2ResultSerializer.Serialize(
            "order_total",
            new ExpressionValue.MoneyValue(128.50m, "USD"),
            computed: true,
            masked: false,
            definitionVersion: 3,
            engineSemanticVersion: "2.0.0");

        using var document = JsonDocument.Parse(json);
        Assert.Equal("1.1.0", document.RootElement.GetProperty("protocol_version").GetString());
        Assert.Equal("money", document.RootElement.GetProperty("value").GetProperty("value_type").GetString());
        Assert.Equal("128.50", document.RootElement.GetProperty("value").GetProperty("amount").GetString());
    }

    [Fact]
    public void EngineResultSerializer_NeverSerializesMaskedRawValue()
    {
        var json = ComputedFieldV2ResultSerializer.Serialize(
            "customer_name",
            new ExpressionValue.StringValue("sensitive-customer-name"),
            computed: false,
            masked: true,
            definitionVersion: 3,
            engineSemanticVersion: "2.0.0");

        using var document = JsonDocument.Parse(json);
        Assert.False(json.Contains("sensitive-customer-name", StringComparison.Ordinal));
        Assert.Equal("null", document.RootElement.GetProperty("value").GetProperty("value_type").GetString());
        Assert.True(document.RootElement.GetProperty("masked").GetBoolean());
    }

    [Fact]
    public void FromExpressionValue_RejectsMissingUnknownAndListValues()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ComputationResultValue.FromExpressionValue(new ExpressionValue.MissingValue()));
        Assert.Throws<InvalidOperationException>(() =>
            ComputationResultValue.FromExpressionValue(new ExpressionValue.UnknownValue()));
        Assert.Throws<InvalidOperationException>(() =>
            ComputationResultValue.FromExpressionValue(new ExpressionValue.ListValue([])));
    }
}
