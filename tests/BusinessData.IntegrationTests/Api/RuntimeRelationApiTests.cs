using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Api;

public sealed class RuntimeRelationApiTests : RuntimeApiTestBase
{
    protected override Task OnInitializedAsync() => SeedRelationPackageAsync();

    [PostgresFact]
    public async Task RelationLinks_CreateListDelete_FullLifecycle()
    {
        var articleId = await CreateRecordAsync("rel_app", "rel_article", """{ "data": { "title": "文章一" } }""");
        var tag1Id = await CreateRecordAsync("rel_app", "rel_tag", """{ "data": { "name": "标签一" } }""");
        var tag2Id = await CreateRecordAsync("rel_app", "rel_tag", """{ "data": { "name": "标签二" } }""");
        var linksPath = RelationLinksPath("rel_app", "rel_article_tags");

        var createResponse = await SendAsync(
            HttpMethod.Post,
            linksPath,
            $$"""{ "source_record_id": "{{articleId:D}}", "target_record_id": "{{tag1Id:D}}" }""");

        Assert.Equal(201, (int)createResponse.StatusCode);
        var created = await ReadJsonAsync(createResponse);
        Assert.Equal(articleId, created.GetProperty("source_record_id").GetGuid());
        Assert.Equal(tag1Id, created.GetProperty("target_record_id").GetGuid());
        Assert.NotEqual(Guid.Empty, created.GetProperty("relationship_id").GetGuid());
        Assert.Equal(DefaultOperatorId, created.GetProperty("created_by").GetGuid());
        Assert.NotEqual(Guid.Empty, created.GetProperty("id").GetGuid());
        Assert.True(created.TryGetProperty("created_at", out _));
        Assert.Contains("source_record_id=", createResponse.Headers.Location?.ToString(), StringComparison.Ordinal);

        var duplicateResponse = await SendAsync(
            HttpMethod.Post,
            linksPath,
            $$"""{ "source_record_id": "{{articleId:D}}", "target_record_id": "{{tag1Id:D}}" }""");
        var duplicateError = await AssertErrorAsync(duplicateResponse, 409, BusinessDataErrorCodes.RelationshipDuplicate);
        Assert.Equal(0, duplicateError.GetProperty("diagnostics").GetArrayLength());

        var secondCreate = await SendAsync(
            HttpMethod.Post,
            linksPath,
            $$"""{ "source_record_id": "{{articleId:D}}", "target_record_id": "{{tag2Id:D}}" }""");
        Assert.Equal(201, (int)secondCreate.StatusCode);

        var listResponse = await SendAsync(
            HttpMethod.Get,
            $"{linksPath}?source_record_id={articleId:D}");
        Assert.Equal(200, (int)listResponse.StatusCode);
        var listed = await ReadJsonAsync(listResponse);
        Assert.Equal(JsonValueKind.Array, listed.ValueKind);
        Assert.Equal(2, listed.GetArrayLength());
        var targets = listed.EnumerateArray()
            .Select(item => item.GetProperty("target_record_id").GetGuid())
            .ToList();
        Assert.Equal([tag1Id, tag2Id], targets);
        Assert.All(
            listed.EnumerateArray(),
            item => Assert.Equal(articleId, item.GetProperty("source_record_id").GetGuid()));

        var deleteResponse = await SendAsync(
            HttpMethod.Delete,
            $"{linksPath}?source_record_id={articleId:D}&target_record_id={tag1Id:D}");
        Assert.Equal(204, (int)deleteResponse.StatusCode);
        Assert.Equal(string.Empty, await deleteResponse.Content.ReadAsStringAsync());

        var listAfterDelete = await SendAsync(
            HttpMethod.Get,
            $"{linksPath}?source_record_id={articleId:D}");
        var remaining = await ReadJsonAsync(listAfterDelete);
        var remainingRelation = Assert.Single(remaining.EnumerateArray());
        Assert.Equal(tag2Id, remainingRelation.GetProperty("target_record_id").GetGuid());

        var deleteAgain = await SendAsync(
            HttpMethod.Delete,
            $"{linksPath}?source_record_id={articleId:D}&target_record_id={tag1Id:D}");
        await AssertErrorAsync(deleteAgain, 404, BusinessDataErrorCodes.RelationshipNotFound);

        var deleteLast = await SendAsync(
            HttpMethod.Delete,
            $"{linksPath}?source_record_id={articleId:D}&target_record_id={tag2Id:D}");
        Assert.Equal(204, (int)deleteLast.StatusCode);

        var emptyList = await SendAsync(
            HttpMethod.Get,
            $"{linksPath}?source_record_id={articleId:D}");
        var emptyBody = await ReadJsonAsync(emptyList);
        Assert.Equal(0, emptyBody.GetArrayLength());
    }

    [PostgresFact]
    public async Task LegacyRelationCreateAndDelete_RequireApplicationAccess()
    {
        var articleId = await CreateRecordAsync("rel_app", "rel_article", """{ "data": { "title": "受保护文章" } }""");
        var tagId = await CreateRecordAsync("rel_app", "rel_tag", """{ "data": { "name": "受保护标签" } }""");
        var linksPath = RelationLinksPath("rel_app", "rel_article_tags");
        using (var create = await SendAsync(
                   HttpMethod.Post,
                   linksPath,
                   $$"""
                   { "source_record_id": "{{articleId:D}}", "target_record_id": "{{tagId:D}}" }
                   """))
        {
            Assert.Equal(201, (int)create.StatusCode);
        }

        await ExecuteSqlAsync(
            """
            DELETE FROM auth.resource_policy
            WHERE resource_type = 'application'
              AND resource_id = 'rel_app'
              AND action = 'access';
            UPDATE auth.resource_policy_revision
            SET revision = revision + 1, updated_at = now()
            WHERE application_id = (
                SELECT id FROM definition.application WHERE application_code = 'rel_app'
            );
            """);

        using var deniedCreate = await SendAsync(
            HttpMethod.Post,
            linksPath,
            $$"""
            { "source_record_id": "{{articleId:D}}", "target_record_id": "{{Guid.NewGuid():D}}" }
            """);
        await AssertErrorAsync(
            deniedCreate,
            403,
            LowCodePlatform.Authorization.Contracts.AuthorizationErrorCodes.ApplicationAccessDenied);

        using var deniedDelete = await SendAsync(
            HttpMethod.Delete,
            $"{linksPath}?source_record_id={articleId:D}&target_record_id={tagId:D}");
        await AssertErrorAsync(
            deniedDelete,
            403,
            LowCodePlatform.Authorization.Contracts.AuthorizationErrorCodes.ApplicationAccessDenied);
    }

    [PostgresFact]
    public async Task RelationLinks_ListRequiresApplicationAccess()
    {
        var articleId = await CreateRecordAsync("rel_app", "rel_article", """{ "data": { "title": "受保护文章" } }""");
        var tagId = await CreateRecordAsync("rel_app", "rel_tag", """{ "data": { "name": "受保护标签" } }""");
        var linksPath = RelationLinksPath("rel_app", "rel_article_tags");
        using (var create = await SendAsync(
                   HttpMethod.Post,
                   linksPath,
                   $$"""{ "source_record_id": "{{articleId:D}}", "target_record_id": "{{tagId:D}}" }"""))
        {
            Assert.Equal(201, (int)create.StatusCode);
        }

        await ExecuteSqlAsync(
            """
            DELETE FROM auth.resource_policy
            WHERE resource_type = 'application'
              AND resource_id = 'rel_app'
              AND action = 'access';
            UPDATE auth.resource_policy_revision
            SET revision = revision + 1, updated_at = now()
            WHERE application_id = (SELECT id FROM definition.application WHERE application_code = 'rel_app');
            """);

        using var response = await SendAsync(
            HttpMethod.Get,
            $"{linksPath}?source_record_id={articleId:D}");
        await AssertErrorAsync(
            response,
            403,
            LowCodePlatform.Authorization.Contracts.AuthorizationErrorCodes.ApplicationAccessDenied);
    }

    [PostgresFact]
    public async Task RelationLinks_InvalidQueryOrBody_Returns400()
    {
        var linksPath = RelationLinksPath("rel_app", "rel_article_tags");

        var missingSource = await SendAsync(HttpMethod.Get, linksPath);
        await AssertErrorAsync(missingSource, 400, "INVALID_REQUEST");

        var invalidSource = await SendAsync(HttpMethod.Get, $"{linksPath}?source_record_id=not-a-guid");
        await AssertErrorAsync(invalidSource, 400, "INVALID_REQUEST");

        var missingTarget = await SendAsync(
            HttpMethod.Delete,
            $"{linksPath}?source_record_id={Guid.NewGuid():D}");
        await AssertErrorAsync(missingTarget, 400, "INVALID_REQUEST");

        var missingBodyFields = await SendAsync(
            HttpMethod.Post,
            linksPath,
            """{ "source_record_id": "00000000-0000-0000-0000-000000000000" }""");
        await AssertErrorAsync(missingBodyFields, 400, "INVALID_REQUEST");
    }

    [PostgresFact]
    public async Task RelationLinks_OneToManyRelationship_Returns422CardinalityViolation()
    {
        await SeedAggregatePackageAsync();
        var response = await SendAsync(
            HttpMethod.Post,
            RelationLinksPath("agg_app", "agg_parent_children"),
            $$"""{ "source_record_id": "{{Guid.NewGuid():D}}", "target_record_id": "{{Guid.NewGuid():D}}" }""");

        await AssertErrorAsync(response, 422, BusinessDataErrorCodes.RelationshipCardinalityViolation);
    }

    [PostgresFact]
    public async Task RelationLinks_UnknownRelationship_Returns404()
    {
        var response = await SendAsync(
            HttpMethod.Get,
            $"{RelationLinksPath("rel_app", "missing_relationship")}?source_record_id={Guid.NewGuid():D}");

        await AssertErrorAsync(response, 404, BusinessDataErrorCodes.RelationshipNotFound);
    }

    private async Task<Guid> CreateRecordAsync(string applicationCode, string entityCode, string json)
    {
        var response = await SendAsync(HttpMethod.Post, RecordPath(applicationCode, entityCode), json);
        Assert.Equal(201, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        return body.GetProperty("id").GetGuid();
    }
}
