using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Api;

public sealed class RuntimeAggregateApiTests : RuntimeApiTestBase
{
    protected override Task OnInitializedAsync() => SeedAggregatePackageAsync();

    [PostgresFact]
    public async Task LegacyAggregateCreateEndpoint_IsPermanentlyDisabled()
    {
        var before = await CountRowsAsync("business_record");
        using var response = await SendAsync(HttpMethod.Post, RecordPath("agg_app", "agg_parent"),
            """
            {
              "data": { "title": "父记录" },
              "children": { "agg_parent_children": [ { "label": "子记录一" }, { "label": "子记录二" } ] }
            }
            """);
        await AssertErrorAsync(response, 403, "LEGACY_WRITE_DISABLED");
        Assert.Equal(before, await CountRowsAsync("business_record"));
    }

    [PostgresFact]
    public async Task LegacyAggregateCreateWithInvalidOrUnknownChildren_IsPermanentlyDisabled()
    {
        var before = await CountRowsAsync("business_record");
        using (var invalid = await SendAsync(HttpMethod.Post, RecordPath("agg_app", "agg_parent"),
                   """{ "data": { "title": "invalid" }, "children": { "agg_parent_children": [ {} ] } }"""))
            await AssertErrorAsync(invalid, 403, "LEGACY_WRITE_DISABLED");
        using (var unknown = await SendAsync(HttpMethod.Post, RecordPath("agg_app", "agg_parent"),
                   """{ "data": { "title": "unknown" }, "children": { "unknown_relationship": [ {} ] } }"""))
            await AssertErrorAsync(unknown, 403, "LEGACY_WRITE_DISABLED");
        Assert.Equal(before, await CountRowsAsync("business_record"));
    }
}
