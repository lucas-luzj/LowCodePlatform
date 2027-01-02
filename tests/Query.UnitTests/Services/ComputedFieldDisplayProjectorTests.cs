using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Expressions.Contracts;
using LowCodePlatform.Expressions.Engine.Functions;
using LowCodePlatform.Expressions.Engine.Parsing;
using LowCodePlatform.Query.Application.Services;
using LowCodePlatform.Query.Contracts;
using Xunit;

namespace LowCodePlatform.Query.UnitTests.Services;

public sealed class ComputedFieldDisplayProjectorTests
{
    [Fact]
    public void EvaluateRow_EmitsTypedComputationResultForAuthorizedDisplayField()
    {
        var definition = RuntimeDefinition(
            "total",
            """{"kind":"field_ref","field":"quantity"}""",
            ["quantity", "total"]);
        var plan = Plan(
            definition,
            masked: false,
            new Dictionary<string, ComputedFieldDisplayProjector.ComputedFieldRuntimeDefinition>
            {
                ["total"] = definition
            },
            new Dictionary<string, JsonElement>
            {
                ["quantity"] = Json("""{"field_id":"quantity","type":"integer"}""")
            });
        var row = Row(("quantity", Json("7")));

        var result = ComputedFieldDisplayProjector.EvaluateRow(row, plan);

        var computation = result["total"]!.Value;
        Assert.Equal("total", computation.GetProperty("field_id").GetString());
        Assert.True(computation.GetProperty("computed").GetBoolean());
        Assert.False(computation.GetProperty("masked").GetBoolean());
        Assert.Equal("integer", computation.GetProperty("value").GetProperty("value_type").GetString());
        Assert.Equal(7, computation.GetProperty("value").GetProperty("value").GetInt32());
    }

    [Fact]
    public void EvaluateRow_MaskedRootEmitsNullWithoutReadingDependencies()
    {
        var definition = RuntimeDefinition(
            "total",
            """{"kind":"field_ref","field":"quantity"}""",
            ["quantity", "total"]);
        var plan = Plan(
            definition,
            masked: true,
            new Dictionary<string, ComputedFieldDisplayProjector.ComputedFieldRuntimeDefinition>
            {
                ["total"] = definition
            },
            new Dictionary<string, JsonElement>
            {
                ["quantity"] = Json("""{"field_id":"quantity","type":"integer"}""")
            });

        var result = ComputedFieldDisplayProjector.EvaluateRow(Row(), plan);

        var computation = result["total"]!.Value;
        Assert.True(computation.GetProperty("masked").GetBoolean());
        Assert.Equal("null", computation.GetProperty("value").GetProperty("value_type").GetString());
        Assert.False(computation.GetProperty("value").TryGetProperty("value", out _));
    }

    [Fact]
    public void EvaluateRow_EvaluatesComputedDependenciesInPinnedTopologicalOrder()
    {
        var subtotal = RuntimeDefinition(
            "subtotal",
            """{"kind":"field_ref","field":"quantity"}""",
            ["quantity", "subtotal"]);
        var total = RuntimeDefinition(
            "total",
            """{"kind":"field_ref","field":"subtotal"}""",
            ["quantity", "subtotal", "total"]);
        var plan = Plan(
            total,
            masked: false,
            new Dictionary<string, ComputedFieldDisplayProjector.ComputedFieldRuntimeDefinition>
            {
                ["subtotal"] = subtotal,
                ["total"] = total
            },
            new Dictionary<string, JsonElement>
            {
                ["quantity"] = Json("""{"field_id":"quantity","type":"integer"}"""),
                ["subtotal"] = Json("""{"field_id":"subtotal","type":"integer","computed":{}}"""),
                ["total"] = Json("""{"field_id":"total","type":"integer","computed":{}}""")
            });

        var result = ComputedFieldDisplayProjector.EvaluateRow(Row(("quantity", Json("11"))), plan);

        Assert.Equal(11, result["total"]!.Value.GetProperty("value").GetProperty("value").GetInt32());
    }

    [Fact]
    public void EvaluateRow_UnknownDependencyTypeFailsClosed()
    {
        var definition = RuntimeDefinition(
            "total",
            """{"kind":"field_ref","field":"quantity"}""",
            ["quantity", "total"]);
        var plan = Plan(
            definition,
            masked: false,
            new Dictionary<string, ComputedFieldDisplayProjector.ComputedFieldRuntimeDefinition>
            {
                ["total"] = definition
            },
            new Dictionary<string, JsonElement>
            {
                ["quantity"] = Json("""{"field_id":"quantity","type":"unsupported"}""")
            });

        var exception = Assert.Throws<QueryException>(() =>
            ComputedFieldDisplayProjector.EvaluateRow(Row(("quantity", Json("11"))), plan));

        Assert.Equal(QueryErrorCodes.QueryComputedFieldEvaluationFailed, exception.Code);
    }

    private static ComputedFieldDisplayProjector.ComputedFieldRuntimeDefinition RuntimeDefinition(
        string fieldId,
        string expressionJson,
        IReadOnlyList<string> order)
    {
        var expression = new ComputedFieldV2ExpressionParser().Parse(
            Json(expressionJson),
            ExpressionParseOptions.ForComputedField(ComputedFieldMode.Display));
        return new ComputedFieldDisplayProjector.ComputedFieldRuntimeDefinition(
            fieldId,
            "display",
            expression,
            2,
            order);
    }

    private static ComputedFieldDisplayProjector.ComputedFieldDisplayPlan Plan(
        ComputedFieldDisplayProjector.ComputedFieldRuntimeDefinition root,
        bool masked,
        IReadOnlyDictionary<string, ComputedFieldDisplayProjector.ComputedFieldRuntimeDefinition> computed,
        IReadOnlyDictionary<string, JsonElement> dependencies) =>
        new(
            1,
            "2.0.0",
            RecordScopeAst.All(),
            new Dictionary<string, ComputedFieldDisplayProjector.AuthorizedComputedField>
            {
                [root.FieldId] = new(root, masked)
            },
            computed,
            dependencies,
            JsonExpressionFunctionRegistryLoader.LoadEmbeddedDefault());

    private static QueryResultRow Row(params (string FieldId, JsonElement Value)[] fields) =>
        new(
            Guid.NewGuid(),
            1,
            fields.ToDictionary(item => item.FieldId, item => (JsonElement?)item.Value, StringComparer.Ordinal),
            null);

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
