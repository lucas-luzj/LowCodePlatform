using LowCodePlatform.BusinessData.Application.Services;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessData.UnitTests.Runtime.Fakes;
using LowCodePlatform.Definition.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessData.UnitTests.Runtime;

public sealed class RecordIdentityResolverTests
{
    [Fact]
    public async Task ResolvePublishedEntityAsync_ReturnsStableIdsAndInvolvingRelationships()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var entity = await harness.IdentityResolver.ResolvePublishedEntityAsync(
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.SalesOrderEntityCode);

        Assert.Equal(RuntimeTestData.ApplicationDbId, entity.ApplicationDbId);
        Assert.Equal(RuntimeTestData.ApplicationCode, entity.ApplicationCode);
        Assert.Equal(RuntimeTestData.SalesOrderEntityId, entity.EntityDbId);
        Assert.Equal(RuntimeTestData.SalesOrderEntityCode, entity.EntityCode);
        Assert.Equal(1, entity.DefinitionVersion);
        Assert.Equal(DefinitionLifecycleStatus.Published, entity.Status);
        Assert.Equal(RuntimeTestData.SalesOrderEntityId, entity.EntityRecord.Id);
        Assert.Equal(
            ["customer_orders", "order_items"],
            entity.Relationships.Select(relationship => relationship.DefinitionId).OrderBy(code => code, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task ResolvePublishedEntityAsync_FiltersRelationshipsToTheRequestedEntity()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var customer = await harness.IdentityResolver.ResolvePublishedEntityAsync(
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.CustomerEntityCode);
        var product = await harness.IdentityResolver.ResolvePublishedEntityAsync(
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.ProductEntityCode);
        var item = await harness.IdentityResolver.ResolvePublishedEntityAsync(
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.SalesOrderItemEntityCode);

        Assert.Equal(["customer_orders"], customer.Relationships.Select(relationship => relationship.DefinitionId).ToArray());
        Assert.Equal(["item_product"], product.Relationships.Select(relationship => relationship.DefinitionId).ToArray());
        Assert.Equal(
            ["item_product", "order_items"],
            item.Relationships.Select(relationship => relationship.DefinitionId).OrderBy(code => code, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task ResolvePublishedEntityAsync_ExplicitVersion_ReturnsRequestedVersion()
    {
        var harness = CreateVersionedHarness();
        var entityV2 = await harness.IdentityResolver.ResolvePublishedEntityAsync(
            "versioned_app",
            "order",
            version: 2);

        Assert.Equal(2, entityV2.DefinitionVersion);
        Assert.Equal(2, entityV2.EntityRecord.Version);
        Assert.Equal(RuntimeTestData.ApplicationDbId, entityV2.EntityDbId);
    }

    [Fact]
    public async Task ResolvePublishedEntityAsync_UsesIdentityLookupForMasterDefinitionId()
    {
        var harness = CreateVersionedHarness();
        var masterId = Guid.Parse("12121212-1212-1212-1212-121212121212");
        var resolver = new RecordIdentityResolver(
            harness.Applications,
            harness.Definitions,
            new StubDefinitionIdentityLookup(masterId));

        var entity = await resolver.ResolvePublishedEntityAsync("versioned_app", "order");

        Assert.Equal(masterId, entity.EntityDbId);
        Assert.Equal(2, entity.DefinitionVersion);
    }

    [Fact]
    public async Task ResolvePublishedEntityAsync_UnknownApplication_ThrowsApplicationNotFound()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.IdentityResolver.ResolvePublishedEntityAsync("missing_app", "customer"));

        Assert.Equal(BusinessDataErrorCodes.ApplicationNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task ResolvePublishedEntityAsync_ArchivedApplication_IsUnavailableToRuntime()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        harness.Applications.Add(
            RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, RuntimeTestData.ApplicationCode)
                with { Status = "archived" });

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.IdentityResolver.ResolvePublishedEntityAsync(
                RuntimeTestData.ApplicationCode,
                RuntimeTestData.CustomerEntityCode));

        Assert.Equal(BusinessDataErrorCodes.ApplicationNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task ResolvePublishedEntityAsync_UnknownEntity_ThrowsEntityDefinitionNotFound()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.IdentityResolver.ResolvePublishedEntityAsync(RuntimeTestData.ApplicationCode, "missing_entity"));

        Assert.Equal(BusinessDataErrorCodes.EntityDefinitionNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Theory]
    [InlineData(DefinitionLifecycleStatus.Draft)]
    [InlineData(DefinitionLifecycleStatus.Validated)]
    [InlineData(DefinitionLifecycleStatus.Deprecated)]
    public async Task ResolvePublishedEntityAsync_NoPublishedVersion_ThrowsEntityDefinitionNotFound(string status)
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, RuntimeTestData.ApplicationCode));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.CustomerEntityId,
            RuntimeTestData.CustomerEntityCode,
            """[{ "field_id": "name", "type": "string", "required": true }]""",
            status: status));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.IdentityResolver.ResolvePublishedEntityAsync(RuntimeTestData.ApplicationCode, RuntimeTestData.CustomerEntityCode));

        Assert.Equal(BusinessDataErrorCodes.EntityDefinitionNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Theory]
    [InlineData(DefinitionLifecycleStatus.Draft)]
    [InlineData(DefinitionLifecycleStatus.Validated)]
    [InlineData(DefinitionLifecycleStatus.Deprecated)]
    public async Task ResolvePublishedEntityAsync_ExplicitNonPublishedVersion_ThrowsEntityDefinitionNotPublished(string status)
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, RuntimeTestData.ApplicationCode));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.CustomerEntityId,
            RuntimeTestData.CustomerEntityCode,
            """[{ "field_id": "name", "type": "string", "required": true }]""",
            status: status));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.IdentityResolver.ResolvePublishedEntityAsync(
                RuntimeTestData.ApplicationCode,
                RuntimeTestData.CustomerEntityCode,
                version: 1));

        Assert.Equal(BusinessDataErrorCodes.EntityDefinitionNotPublished, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public async Task ResolvePublishedEntityAsync_NewerDraft_IsIgnoredAndLatestPublishedIsReturned()
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, "versioned_app"));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            "versioned_app",
            RuntimeTestData.ApplicationDbId,
            "order",
            """[{ "field_id": "name", "type": "string", "required": true }]""",
            version: 1,
            status: DefinitionLifecycleStatus.Published));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            "versioned_app",
            RuntimeTestData.ApplicationDbId,
            "order",
            """[{ "field_id": "name", "type": "string", "required": true }, { "field_id": "note", "type": "string", "required": false }]""",
            version: 2,
            status: DefinitionLifecycleStatus.Draft));

        var entity = await harness.IdentityResolver.ResolvePublishedEntityAsync("versioned_app", "order");

        Assert.Equal(1, entity.DefinitionVersion);
        Assert.Equal(DefinitionLifecycleStatus.Published, entity.Status);
    }

    [Fact]
    public async Task ResolvePublishedEntityAsync_ExplicitMissingVersion_ThrowsEntityDefinitionNotFound()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.IdentityResolver.ResolvePublishedEntityAsync(
                RuntimeTestData.ApplicationCode,
                RuntimeTestData.CustomerEntityCode,
                version: 99));

        Assert.Equal(BusinessDataErrorCodes.EntityDefinitionNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task ResolvePublishedRelationshipAsync_ParsesRelationshipDefinition()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var relationship = await harness.IdentityResolver.ResolvePublishedRelationshipAsync(
            RuntimeTestData.ApplicationCode,
            "customer_orders");

        Assert.Equal(RuntimeTestData.ApplicationDbId, relationship.ApplicationDbId);
        Assert.Equal(RuntimeTestData.CustomerOrdersRelationshipId, relationship.RelationshipDbId);
        Assert.Equal("customer_orders", relationship.RelationshipCode);
        Assert.Equal("one_to_many", relationship.RelationshipType);
        Assert.Equal(RuntimeTestData.CustomerEntityCode, relationship.SourceEntityCode);
        Assert.Equal(RuntimeTestData.CustomerEntityId, relationship.SourceEntityDbId);
        Assert.Equal(RuntimeTestData.SalesOrderEntityCode, relationship.TargetEntityCode);
        Assert.Equal(RuntimeTestData.SalesOrderEntityId, relationship.TargetEntityDbId);
        Assert.Equal("customer_id", relationship.TargetFieldId);
        Assert.Equal("independent", relationship.Ownership);
        Assert.Equal("restrict", relationship.DeletePolicy);
    }

    [Fact]
    public async Task ResolvePublishedRelationshipAsync_ManyToMany_HasNoTargetFieldId()
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, RuntimeTestData.ApplicationCode));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            "student",
            """[{ "field_id": "name", "type": "string", "required": true }]"""));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            Guid.Parse("10000000-0000-0000-0000-000000000002"),
            "course",
            """[{ "field_id": "title", "type": "string", "required": true }]"""));
        harness.Definitions.Add(RuntimeTestData.RelationshipDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            Guid.Parse("10000000-0000-0000-0000-000000000003"),
            "student_courses",
            "many_to_many",
            "student",
            "course",
            deletePolicy: "cascade"));

        var relationship = await harness.IdentityResolver.ResolvePublishedRelationshipAsync(
            RuntimeTestData.ApplicationCode,
            "student_courses");

        Assert.Equal("many_to_many", relationship.RelationshipType);
        Assert.Null(relationship.TargetFieldId);
        Assert.Equal("cascade", relationship.DeletePolicy);
    }

    [Fact]
    public async Task ResolvePublishedRelationshipAsync_UnknownRelationship_ThrowsRelationshipNotFound()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.IdentityResolver.ResolvePublishedRelationshipAsync(RuntimeTestData.ApplicationCode, "missing_relationship"));

        Assert.Equal(BusinessDataErrorCodes.RelationshipNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task ResolvePublishedRelationshipAsync_NoPublishedVersion_ThrowsRelationshipNotFound()
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, RuntimeTestData.ApplicationCode));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.CustomerEntityId,
            RuntimeTestData.CustomerEntityCode,
            """[{ "field_id": "name", "type": "string", "required": true }]"""));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.SalesOrderEntityId,
            RuntimeTestData.SalesOrderEntityCode,
            """[{ "field_id": "customer_id", "type": "reference", "required": true, "type_config": { "target_entity_id": "customer" } }]"""));
        harness.Definitions.Add(RuntimeTestData.RelationshipDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.CustomerOrdersRelationshipId,
            "customer_orders",
            "one_to_many",
            RuntimeTestData.CustomerEntityCode,
            RuntimeTestData.SalesOrderEntityCode,
            targetFieldId: "customer_id",
            status: DefinitionLifecycleStatus.Draft));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.IdentityResolver.ResolvePublishedRelationshipAsync(RuntimeTestData.ApplicationCode, "customer_orders"));

        Assert.Equal(BusinessDataErrorCodes.RelationshipNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task ResolvePublishedRelationshipAsync_NewerDraft_IsIgnoredAndLatestPublishedIsReturned()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        harness.Definitions.Add(RuntimeTestData.RelationshipDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            RuntimeTestData.CustomerOrdersRelationshipId,
            "customer_orders",
            "one_to_many",
            RuntimeTestData.CustomerEntityCode,
            RuntimeTestData.SalesOrderEntityCode,
            targetFieldId: "customer_id",
            version: 2,
            status: DefinitionLifecycleStatus.Draft));

        var relationship = await harness.IdentityResolver.ResolvePublishedRelationshipAsync(
            RuntimeTestData.ApplicationCode,
            "customer_orders");

        Assert.Equal(1, relationship.DefinitionVersion);
        Assert.Equal(DefinitionLifecycleStatus.Published, relationship.Status);
    }

    private static RuntimeHarness CreateVersionedHarness()
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, "versioned_app"));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            "versioned_app",
            RuntimeTestData.ApplicationDbId,
            "order",
            """[{ "field_id": "name", "type": "string", "required": true }]""",
            version: 1));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            "versioned_app",
            RuntimeTestData.ApplicationDbId,
            "order",
            """[{ "field_id": "name", "type": "string", "required": true }, { "field_id": "note", "type": "string", "required": false }]""",
            version: 2));
        return harness;
    }

    private sealed class StubDefinitionIdentityLookup : IDefinitionIdentityLookup
    {
        private readonly Guid _masterId;

        public StubDefinitionIdentityLookup(Guid masterId) => _masterId = masterId;

        public Task<Guid?> GetDefinitionMasterIdAsync(
            string applicationCode,
            string definitionType,
            string definitionCode,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<Guid?>(_masterId);
    }
}
