using System.Text.Json;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Query.Application.Schema;
using LowCodePlatform.Query.Contracts;
using Xunit;

namespace LowCodePlatform.Query.UnitTests.Validation;

public sealed class JsonBqmSchemaValidatorTests
{
    private static readonly JsonBqmSchemaValidator Validator = JsonBqmSchemaValidator.CreateDefault();

    private static IReadOnlyList<Diagnostic> Validate(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Validator.Validate(document.RootElement);
    }

    [Fact]
    public void CreateDefault_ResolvesFrozenSchemaFromRepository()
    {
        Assert.EndsWith(
            Path.Combine("definitions", "schemas", "query", "bqm-query.schema.json"),
            Validator.SchemaFilePath,
            StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Validator.SchemaFilePath));
    }

    [Fact]
    public void Validate_MinimalQuery_ReturnsNoDiagnostics()
    {
        var diagnostics = Validate("""{ "source": { "entity_id": "sales_order" } }""");

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Validate_FullQuery_ReturnsNoDiagnostics()
    {
        var diagnostics = Validate("""
            {
              "query_id": "sales_order_list",
              "query_version": 1,
              "source": { "entity_id": "sales_order" },
              "projection": [
                { "field_id": "order_no" },
                { "field_id": "total_amount", "alias": "amount" }
              ],
              "relationships": [
                {
                  "relationship_id": "order_items",
                  "alias": "items",
                  "mode": "exists",
                  "projection": [{ "field_id": "quantity" }],
                  "filter": {
                    "operator": "and",
                    "conditions": [
                      { "field_id": "discount", "operator": "between", "values": [0.1, 0.9] }
                    ]
                  }
                }
              ],
              "filter": {
                "operator": "and",
                "conditions": [
                  { "field_id": "business_status", "operator": "eq", "value": "submitted" },
                  { "field_id": "order_date", "operator": "is_not_null" },
                  { "field_id": "order_no", "operator": "in", "values": ["SO-1", "SO-2"] }
                ]
              },
              "group_by": ["business_status"],
              "aggregates": [
                { "function": "count", "alias": "total" },
                { "function": "sum", "field_id": "total_amount", "alias": "sum_amount" }
              ],
              "sort": [{ "field_id": "order_date", "direction": "desc" }],
              "pagination": { "mode": "cursor", "page": 1, "page_size": 50, "cursor": "abc" }
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Validate_UnknownTopLevelProperty_IsRejectedAsSqlInjection()
    {
        var diagnostics = Validate("""
            {
              "source": { "entity_id": "sales_order" },
              "sql": "SELECT * FROM business.business_record"
            }
            """);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, d.Code));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains(diagnostics, d => d.Message.Contains("sql", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_SqlInjectionInFieldId_IsRejected()
    {
        var diagnostics = Validate("""
            {
              "source": { "entity_id": "sales_order" },
              "projection": [{ "field_id": "order_no; DROP TABLE business.business_record" }]
            }
            """);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, d.Code));
    }

    [Fact]
    public void Validate_SqlInjectionInEntityId_IsRejected()
    {
        var diagnostics = Validate("""
            {
              "source": { "entity_id": "sales_order' OR 1=1 --" }
            }
            """);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, d.Code));
    }

    [Fact]
    public void Validate_UnsupportedFilterOperator_IsRejected()
    {
        var diagnostics = Validate("""
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "and",
                "conditions": [
                  { "field_id": "order_no", "operator": "like", "value": "%SO%" }
                ]
              }
            }
            """);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, d.Code));
    }

    [Fact]
    public void Validate_UnknownFilterProperty_IsRejected()
    {
        var diagnostics = Validate("""
            {
              "source": { "entity_id": "sales_order" },
              "filter": {
                "operator": "and",
                "conditions": [
                  { "field_id": "order_no", "operator": "eq", "value": "SO-1", "raw_sql": "1=1" }
                ]
              }
            }
            """);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, d.Code));
    }

    [Fact]
    public void Validate_MissingSource_IsRejected()
    {
        var diagnostics = Validate("""{ "projection": [{ "field_id": "order_no" }] }""");

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, d.Code));
    }

    [Fact]
    public void Validate_PageSizeOverBudget_IsRejected()
    {
        var diagnostics = Validate("""
            {
              "source": { "entity_id": "sales_order" },
              "pagination": { "page_size": 201 }
            }
            """);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, d.Code));
    }

    [Fact]
    public void Validate_InvalidPaginationMode_IsRejected()
    {
        var diagnostics = Validate("""
            {
              "source": { "entity_id": "sales_order" },
              "pagination": { "mode": "offset; drop table x" }
            }
            """);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, d.Code));
    }

    [Fact]
    public void Validate_RelationshipMissingAlias_IsRejected()
    {
        var diagnostics = Validate("""
            {
              "source": { "entity_id": "sales_order" },
              "relationships": [{ "relationship_id": "order_items" }]
            }
            """);

        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, d.Code));
    }

    [Fact]
    public void Validate_UndefinedElement_ReturnsSchemaInvalidDiagnostic()
    {
        var diagnostics = Validator.Validate(default);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, diagnostic.Code);
    }
}
