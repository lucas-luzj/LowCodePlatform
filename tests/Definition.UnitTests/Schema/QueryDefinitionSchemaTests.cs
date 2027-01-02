using LowCodePlatform.Definition.Application.Schema;
using LowCodePlatform.Definition.Contracts;
using Xunit;

namespace LowCodePlatform.Definition.UnitTests.Schema;

public sealed class QueryDefinitionSchemaTests
{
    private static readonly JsonDefinitionSchemaValidator Validator = JsonDefinitionSchemaValidator.CreateDefault();

    private const string ValidQueryDefinition = """
        {
          "definition_id": "customer_list",
          "definition_type": "query",
          "schema_version": "1.0.0",
          "definition_version": 1,
          "application_id": "crm_app",
          "name": "Customer List",
          "content": {
            "entity": {
              "definition_id": "customer",
              "definition_version": 3,
              "content_hash": "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            },
            "projection": ["name", "status"],
            "filter": {
              "operator": "and",
              "conditions": [
                {
                  "field_id": "status",
                  "operator": "eq",
                  "parameter": "status",
                  "required": false
                }
              ]
            },
            "sort": [
              { "field_id": "created_at", "direction": "desc" }
            ],
            "pagination": {
              "mode": "offset",
              "default_page_size": 20,
              "max_page_size": 100
            },
            "parameters": [
              { "name": "status", "type": "string", "required": false }
            ],
            "compiler_version": "bqm-1.0.0",
            "runtime_version": "bqm-1.0.0"
          }
        }
        """;

    [Fact]
    public void Validate_ExactVersionQueryDefinition_Passes()
    {
        var result = Validator.Validate(ValidQueryDefinition, DefinitionContractConstants.TypeQueryDefinition);

        Assert.True(result.Valid, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Contains(DefinitionContractConstants.TypeQueryDefinition, DefinitionContractConstants.SupportedDefinitionTypes);
    }

    [Fact]
    public void Validate_QueryDefinitionWithoutPinnedEntityVersion_Fails()
    {
        var invalid = ValidQueryDefinition.Replace(
            "\"definition_version\": 3,",
            "\"unexpected_version\": 3,",
            StringComparison.Ordinal);

        var result = Validator.Validate(invalid, DefinitionContractConstants.TypeQueryDefinition);

        Assert.False(result.Valid);
    }

    [Fact]
    public void Validate_QueryDefinitionRejectsUnknownCompilerVersion()
    {
        var invalid = ValidQueryDefinition.Replace("bqm-1.0.0", "bqm-latest", StringComparison.Ordinal);

        var result = Validator.Validate(invalid, DefinitionContractConstants.TypeQueryDefinition);

        Assert.False(result.Valid);
    }
}
