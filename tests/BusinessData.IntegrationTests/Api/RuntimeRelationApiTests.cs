using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Api;

public sealed class RuntimeRelationApiTests : RuntimeApiTestBase
{
    protected override Task OnInitializedAsync() => SeedRelationPackageAsync();

    [PostgresFact]
    public async Task LegacyRelationCreateAndDeleteEndpoints_ArePermanentlyDisabled()
    {
        var path = RelationLinksPath("rel_app", "rel_article_tags");
        using (var create = await SendAsync(HttpMethod.Post, path,
                   $$"""{ "source_record_id": "{{Guid.NewGuid():D}}", "target_record_id": "{{Guid.NewGuid():D}}" }"""))
            await AssertErrorAsync(create, 403, "LEGACY_WRITE_DISABLED");
        using var delete = await SendAsync(HttpMethod.Delete,
            $"{path}?source_record_id={Guid.NewGuid():D}&target_record_id={Guid.NewGuid():D}");
        await AssertErrorAsync(delete, 403, "LEGACY_WRITE_DISABLED");
    }

    [PostgresFact]
    public async Task RelationLinks_ListRequiresApplicationAccess()
    {
        var path = RelationLinksPath("rel_app", "rel_article_tags");
        await ExecuteSqlAsync(
            """
            DELETE FROM auth.resource_policy
            WHERE resource_type='application' AND resource_id='rel_app' AND action='access';
            UPDATE auth.resource_policy_revision SET revision=revision+1, updated_at=now()
            WHERE application_id=(SELECT id FROM definition.application WHERE application_code='rel_app');
            """);
        using var response = await SendAsync(HttpMethod.Get, $"{path}?source_record_id={Guid.NewGuid():D}");
        await AssertErrorAsync(response, 403, AuthorizationErrorCodes.ApplicationAccessDenied);
    }

    [PostgresFact]
    public async Task RelationLinks_InvalidReadQuery_Returns400()
    {
        var path = RelationLinksPath("rel_app", "rel_article_tags");
        using (var missing = await SendAsync(HttpMethod.Get, path))
            await AssertErrorAsync(missing, 400, "INVALID_REQUEST");
        using var invalid = await SendAsync(HttpMethod.Get, $"{path}?source_record_id=not-a-guid");
        await AssertErrorAsync(invalid, 400, "INVALID_REQUEST");
    }

    [PostgresFact]
    public async Task RelationLinks_UnknownRelationship_Returns404()
    {
        using var response = await SendAsync(HttpMethod.Get,
            $"{RelationLinksPath("rel_app", "missing_relationship")}?source_record_id={Guid.NewGuid():D}");
        await AssertErrorAsync(response, 404, BusinessDataErrorCodes.RelationshipNotFound);
    }
}
