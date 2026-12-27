using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Api;

public sealed class RuntimeAggregateApiTests : RuntimeApiTestBase
{
    protected override Task OnInitializedAsync() => SeedAggregatePackageAsync();

    [PostgresFact]
    public async Task CreateRecord_WithChildren_PersistsParentAndChildRecords()
    {
        var createResponse = await SendAsync(
            HttpMethod.Post,
            RecordPath("agg_app", "agg_parent"),
            """
            {
              "data": { "title": "父记录" },
              "children": {
                "agg_parent_children": [
                  { "label": "子记录一" },
                  { "label": "子记录二" }
                ]
              }
            }
            """);

        Assert.Equal(201, (int)createResponse.StatusCode);
        Assert.Equal("\"1\"", createResponse.Headers.ETag?.Tag);

        var created = await ReadJsonAsync(createResponse);
        var parentId = created.GetProperty("id").GetGuid();
        Assert.Equal("agg_parent", created.GetProperty("entity_code").GetString());

        var children = created.GetProperty("children").GetProperty("agg_parent_children");
        Assert.Equal(JsonValueKind.Array, children.ValueKind);
        Assert.Equal(2, children.GetArrayLength());

        var childIds = new List<Guid>();
        var labels = new List<string>();
        foreach (var child in children.EnumerateArray())
        {
            Assert.Equal("agg_child", child.GetProperty("entity_code").GetString());
            Assert.Equal(parentId, Guid.Parse(child.GetProperty("data").GetProperty("parent_id").GetString()!));
            labels.Add(child.GetProperty("data").GetProperty("label").GetString()!);
            childIds.Add(child.GetProperty("id").GetGuid());
        }

        Assert.Equal(["子记录一", "子记录二"], labels);
        Assert.Equal(3, await CountRowsAsync("business_record"));

        foreach (var childId in childIds)
        {
            var childResponse = await SendAsync(
                HttpMethod.Get,
                $"{RecordPath("agg_app", "agg_child")}/{childId:D}");
            Assert.Equal(200, (int)childResponse.StatusCode);
            var fetched = await ReadJsonAsync(childResponse);
            Assert.Equal(parentId, Guid.Parse(fetched.GetProperty("data").GetProperty("parent_id").GetString()!));
        }
    }

    [PostgresFact]
    public async Task CreateRecord_WithInvalidChild_RollsBackWholeAggregate()
    {
        var response = await SendAsync(
            HttpMethod.Post,
            RecordPath("agg_app", "agg_parent"),
            """
            {
              "data": { "title": "回滚父记录" },
              "children": {
                "agg_parent_children": [
                  { "label": "合法子记录" },
                  { }
                ]
              }
            }
            """);

        var error = await AssertErrorAsync(response, 422, BusinessDataErrorCodes.FieldRequired);
        var diagnostics = error.GetProperty("diagnostics");
        Assert.True(diagnostics.GetArrayLength() > 0);
        var diagnostic = diagnostics[0];
        Assert.Equal("children.agg_parent_children[1].data.label", diagnostic.GetProperty("path").GetString());

        Assert.Equal(0, await CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task CreateRecord_WithUnknownChildRelationship_Returns404()
    {
        var response = await SendAsync(
            HttpMethod.Post,
            RecordPath("agg_app", "agg_parent"),
            """
            {
              "data": { "title": "未知关系" },
              "children": {
                "unknown_relationship": [ { "label": "x" } ]
              }
            }
            """);

        var error = await AssertErrorAsync(response, 404, BusinessDataErrorCodes.RelationshipNotFound);
        Assert.Equal(0, error.GetProperty("diagnostics").GetArrayLength());
    }
}
