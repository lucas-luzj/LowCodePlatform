using System.Text.Json;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.Domain.Filtering;
using Xunit;

namespace LowCodePlatform.Query.UnitTests.Validation;

public sealed class FilterAstParserTests
{
    private static readonly FilterAstParser Parser = new();

    private static FilterNode Parse(string json) => Parser.Parse(QueryValidationTestData.Json(json));

    private static QueryException AssertBadRequest(Action action, string expectedCode)
    {
        var exception = Assert.Throws<QueryException>(action);
        Assert.Equal(expectedCode, exception.Code);
        Assert.Equal(400, exception.HttpStatusCode);
        return exception;
    }

    [Fact]
    public void Parse_NullOrUndefined_ReturnsNull()
    {
        Assert.Null(Parser.Parse(null));
        Assert.Null(Parser.Parse((JsonElement?)QueryValidationTestData.Json("null")));
    }

    [Fact]
    public void Parse_AndGroup_ProducesTypedAst()
    {
        var node = Parse("""
            {
              "operator": "and",
              "conditions": [
                { "field_id": "business_status", "operator": "eq", "value": "submitted" },
                { "field_id": "order_no", "operator": "starts_with", "value": "SO-" }
              ]
            }
            """);

        var group = Assert.IsType<FilterGroupNode>(node);
        Assert.Equal("and", group.Operator);
        Assert.Equal(2, group.Conditions.Count);

        var first = Assert.IsType<FilterConditionNode>(group.Conditions[0]);
        Assert.Equal("business_status", first.FieldId);
        Assert.Equal("eq", first.Operator);
        Assert.NotNull(first.Value);
        Assert.Equal("submitted", first.Value!.Value.GetString());

        var second = Assert.IsType<FilterConditionNode>(group.Conditions[1]);
        Assert.Equal("starts_with", second.Operator);
        Assert.Equal("SO-", second.Value!.Value.GetString());
    }

    [Fact]
    public void Parse_NestedNotGroup_WithSingleChild_Succeeds()
    {
        var node = Parse("""
            {
              "operator": "not",
              "conditions": [
                {
                  "operator": "or",
                  "conditions": [
                    { "field_id": "order_no", "operator": "is_null" },
                    { "field_id": "order_no", "operator": "eq", "value": "SO-1" }
                  ]
                }
              ]
            }
            """);

        var root = Assert.IsType<FilterGroupNode>(node);
        Assert.Equal("not", root.Operator);
        var inner = Assert.IsType<FilterGroupNode>(Assert.Single(root.Conditions));
        Assert.Equal("or", inner.Operator);
        Assert.Equal(2, inner.Conditions.Count);
    }

    [Fact]
    public void Parse_UnsupportedOperator_ThrowsOperatorUnsupported()
    {
        AssertBadRequest(
            () => Parse("""{ "operator": "and", "conditions": [{ "field_id": "order_no", "operator": "like", "value": "%SO%" }] }"""),
            QueryErrorCodes.QueryOperatorUnsupported);
    }

    [Fact]
    public void Parse_NotGroupWithMultipleChildren_ThrowsSchemaInvalid()
    {
        AssertBadRequest(
            () => Parse("""
                {
                  "operator": "not",
                  "conditions": [
                    { "field_id": "order_no", "operator": "is_null" },
                    { "field_id": "order_no", "operator": "is_not_null" }
                  ]
                }
                """),
            QueryErrorCodes.QuerySchemaInvalid);
    }

    [Fact]
    public void Parse_EmptyConditionsGroup_ThrowsSchemaInvalid()
    {
        AssertBadRequest(
            () => Parse("""{ "operator": "and", "conditions": [] }"""),
            QueryErrorCodes.QuerySchemaInvalid);
    }

    [Fact]
    public void Parse_MissingValueForComparisonOperator_ThrowsSchemaInvalid()
    {
        AssertBadRequest(
            () => Parse("""{ "operator": "and", "conditions": [{ "field_id": "order_no", "operator": "eq" }] }"""),
            QueryErrorCodes.QuerySchemaInvalid);
    }

    [Fact]
    public void Parse_NullValueForEq_ThrowsValueTypeMismatch()
    {
        AssertBadRequest(
            () => Parse("""{ "operator": "and", "conditions": [{ "field_id": "order_no", "operator": "eq", "value": null }] }"""),
            QueryErrorCodes.QueryValueTypeMismatch);
    }

    [Fact]
    public void Parse_IsNullWithoutValue_Succeeds()
    {
        var node = Parse("""{ "operator": "and", "conditions": [{ "field_id": "order_no", "operator": "is_null" }] }""");

        var group = Assert.IsType<FilterGroupNode>(node);
        var condition = Assert.IsType<FilterConditionNode>(Assert.Single(group.Conditions));
        Assert.Equal("is_null", condition.Operator);
        Assert.Null(condition.Value);
        Assert.Null(condition.Values);
    }

    [Fact]
    public void Parse_IsNullWithValue_ThrowsSchemaInvalid()
    {
        AssertBadRequest(
            () => Parse("""{ "operator": "and", "conditions": [{ "field_id": "order_no", "operator": "is_null", "value": "x" }] }"""),
            QueryErrorCodes.QuerySchemaInvalid);
    }

    [Fact]
    public void Parse_InList_ProducesClonedValues()
    {
        var node = Parse("""{ "operator": "and", "conditions": [{ "field_id": "order_no", "operator": "in", "values": ["SO-1", "SO-2", "SO-3"] }] }""");

        var group = Assert.IsType<FilterGroupNode>(node);
        var condition = Assert.IsType<FilterConditionNode>(Assert.Single(group.Conditions));
        Assert.Equal("in", condition.Operator);
        Assert.Null(condition.Value);
        Assert.NotNull(condition.Values);
        Assert.Equal(3, condition.Values!.Count);
        Assert.Equal("SO-2", condition.Values[1].GetString());
    }

    [Fact]
    public void Parse_InListOverBudget_ThrowsBudgetExceeded()
    {
        var values = string.Join(",", Enumerable.Range(0, QueryContractConstants.MaxInListItems + 1).Select(i => $"\"v{i}\""));
        var json = $$"""{ "operator": "and", "conditions": [{ "field_id": "order_no", "operator": "in", "values": [{{values}}] }] }""";

        AssertBadRequest(() => Parse(json), QueryErrorCodes.QueryBudgetExceeded);
    }

    [Fact]
    public void Parse_InListContainingNull_ThrowsValueTypeMismatch()
    {
        AssertBadRequest(
            () => Parse("""{ "operator": "and", "conditions": [{ "field_id": "order_no", "operator": "in", "values": ["SO-1", null] }] }"""),
            QueryErrorCodes.QueryValueTypeMismatch);
    }

    [Fact]
    public void Parse_BetweenWithTwoValues_Succeeds()
    {
        var node = Parse("""{ "operator": "and", "conditions": [{ "field_id": "order_date", "operator": "between", "values": ["2026-01-01", "2026-12-31"] }] }""");

        var group = Assert.IsType<FilterGroupNode>(node);
        var condition = Assert.IsType<FilterConditionNode>(Assert.Single(group.Conditions));
        Assert.Equal("between", condition.Operator);
        Assert.Equal(2, condition.Values!.Count);
    }

    [Theory]
    [InlineData("""{ "operator": "and", "conditions": [{ "field_id": "order_date", "operator": "between", "values": ["2026-01-01"] }] }""")]
    [InlineData("""{ "operator": "and", "conditions": [{ "field_id": "order_date", "operator": "between", "values": ["2026-01-01", "2026-06-01", "2026-12-31"] }] }""")]
    public void Parse_BetweenWithWrongValueCount_ThrowsSchemaInvalid(string json)
    {
        AssertBadRequest(() => Parse(json), QueryErrorCodes.QuerySchemaInvalid);
    }

    [Fact]
    public void Parse_BetweenContainingNull_ThrowsValueTypeMismatch()
    {
        AssertBadRequest(
            () => Parse("""{ "operator": "and", "conditions": [{ "field_id": "order_date", "operator": "between", "values": [null, "2026-12-31"] }] }"""),
            QueryErrorCodes.QueryValueTypeMismatch);
    }

    [Fact]
    public void Parse_DepthAtMaximum_Succeeds()
    {
        var leaf = """{ "field_id": "order_no", "operator": "eq", "value": "SO-1" }""";
        var json = QueryValidationTestData.NestedGroups(QueryContractConstants.MaxFilterDepth, leaf);

        var node = Parse(json);

        Assert.IsType<FilterGroupNode>(node);
    }

    [Fact]
    public void Parse_DepthOverMaximum_ThrowsBudgetExceeded()
    {
        var leaf = """{ "field_id": "order_no", "operator": "eq", "value": "SO-1" }""";
        var json = QueryValidationTestData.NestedGroups(QueryContractConstants.MaxFilterDepth + 1, leaf);

        AssertBadRequest(() => Parse(json), QueryErrorCodes.QueryBudgetExceeded);
    }

    [Fact]
    public void Parse_ConditionCountOverMaximum_ThrowsBudgetExceeded()
    {
        var json = QueryValidationTestData.AndConditions(QueryContractConstants.MaxFilterConditions + 1);

        AssertBadRequest(() => Parse(json), QueryErrorCodes.QueryBudgetExceeded);
    }

    [Fact]
    public void Parse_ConditionCountAtMaximum_Succeeds()
    {
        var json = QueryValidationTestData.AndConditions(QueryContractConstants.MaxFilterConditions);

        var node = Assert.IsType<FilterGroupNode>(Parse(json));
        Assert.Equal(QueryContractConstants.MaxFilterConditions, node.Conditions.Count);
    }

    [Fact]
    public void Parse_InvalidFieldId_ThrowsSchemaInvalid()
    {
        AssertBadRequest(
            () => Parse("""{ "operator": "and", "conditions": [{ "field_id": "order_no; DROP TABLE x", "operator": "eq", "value": "a" }] }"""),
            QueryErrorCodes.QuerySchemaInvalid);
    }

    [Fact]
    public void Parse_UnknownFilterProperty_ThrowsSchemaInvalid()
    {
        AssertBadRequest(
            () => Parse("""{ "operator": "and", "conditions": [{ "field_id": "order_no", "operator": "eq", "value": "SO-1", "sql": "1=1" }] }"""),
            QueryErrorCodes.QuerySchemaInvalid);
    }

    [Fact]
    public void Parse_MissingFieldId_ThrowsSchemaInvalid()
    {
        AssertBadRequest(
            () => Parse("""{ "operator": "and", "conditions": [{ "operator": "eq", "value": "SO-1" }] }"""),
            QueryErrorCodes.QuerySchemaInvalid);
    }
}
