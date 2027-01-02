using System.Text.Json;
using LowCodePlatform.Api.Services;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Infrastructure.Ui;
using Xunit;

namespace LowCodePlatform.Ui.IntegrationTests;

public sealed class BusinessModuleVersionReferenceResolverTests
{
    [Fact]
    public async Task ResolveExactAsync_RequiresExactPublishedEntityHashAndStorageMappingVersion()
    {
        const string applicationCode = "sales_demo";
        const string entityCode = "sales_order";
        const string artifactHash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string mappingHash = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var applicationId = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var entityDbId = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var entityDocument = new DefinitionDocument
        {
            DefinitionId = entityCode,
            DefinitionType = DefinitionContractConstants.TypeEntity,
            SchemaVersion = DefinitionContractConstants.ComputedEntitySchemaVersion,
            DefinitionVersion = 3,
            ApplicationId = applicationCode,
            Name = "Sales Order",
            Content = JsonDocument.Parse("""{"fields":[]}""").RootElement.Clone()
        };
        var now = DateTimeOffset.UtcNow;
        var storedEntity = new StoredDefinitionRecord(
            Guid.NewGuid(),
            applicationId,
            applicationCode,
            entityCode,
            DefinitionContractConstants.TypeEntity,
            3,
            2,
            entityDocument.SchemaVersion,
            DefinitionLifecycleStatus.Published,
            artifactHash,
            entityDocument,
            now,
            null,
            now,
            now);
        var resolvedEntity = new ResolvedEntityDefinition(
            applicationId,
            applicationCode,
            entityDbId,
            entityCode,
            3,
            DefinitionLifecycleStatus.Published,
            storedEntity,
            []);
        var mapping = new StorageMapping(
            Guid.NewGuid(),
            2,
            applicationId,
            entityDbId,
            entityCode,
            3,
            "1.0.0",
            "1.0.0",
            "jsonb",
            "business.business_record",
            StorageMappingStatus.Active,
            new Dictionary<string, FieldStorageMapping>(StringComparer.Ordinal),
            [],
            [],
            new StorageMappingCompatibility(true, true, []),
            mappingHash);
        var entityResolver = new FakeRecordIdentityResolver(resolvedEntity);
        var mappingResolver = new FakeStorageMappingResolver(mapping);
        var resolver = new BusinessModuleVersionReferenceResolver(entityResolver, mappingResolver, new FakeUiDefinitionSnapshotReader(null));

        var resolved = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("entity", entityCode, 3, artifactHash, 2));

        Assert.NotNull(resolved);
        Assert.Equal("entity", resolved!.TargetType);
        Assert.Equal(entityCode, resolved.TargetCode);
        Assert.Equal(3, resolved.TargetVersion);
        Assert.Equal(artifactHash, resolved.ArtifactHash);
        Assert.Equal(2, resolved.MappingVersion);
        Assert.True(resolved.IsPublished);
        Assert.Equal(3, entityResolver.RequestedVersion);
        Assert.Equal(1, mappingResolver.ResolveExistingCallCount);

        var wrongArtifact = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference(
                "entity",
                entityCode,
                3,
                "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
                2));
        Assert.Null(wrongArtifact);

        var wrongMapping = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("entity", entityCode, 3, artifactHash, 1));
        Assert.Null(wrongMapping);

        var unsupported = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("operation", "submit_order", 1, artifactHash, 1));
        Assert.Null(unsupported);
    }

    [Fact]
    public async Task ResolveExactAsync_ResolvesOnlyExactPublishedUiDefinitionRevision()
    {
        const string applicationCode = "sales_demo";
        const string pageId = "sales_order_page";
        const string artifactHash = "sha256:dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
        var now = DateTimeOffset.UtcNow;
        using var contentDocument = JsonDocument.Parse("""{"page_id":"sales_order_page","views":[]}""");
        var published = new UiDefinitionRecord(
            pageId,
            4,
            "published",
            "1.0.0",
            contentDocument.RootElement.Clone(),
            artifactHash,
            now,
            now);
        var uiReader = new FakeUiDefinitionSnapshotReader(published);
        var resolver = new BusinessModuleVersionReferenceResolver(
            new FakeRecordIdentityResolver(null!),
            new FakeStorageMappingResolver(null!),
            uiReader);

        var resolved = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("ui_definition", pageId, 4, artifactHash, 1));

        Assert.NotNull(resolved);
        Assert.Equal(pageId, resolved!.TargetCode);
        Assert.Equal(4, resolved.TargetVersion);
        Assert.Equal(artifactHash, resolved.ArtifactHash);
        Assert.Equal(1, resolved.MappingVersion);
        Assert.True(resolved.IsPublished);
        Assert.Equal(4L, uiReader.RequestedRevision);

        var wrongHash = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference(
                "ui_definition",
                pageId,
                4,
                "sha256:eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee",
                1));
        Assert.Null(wrongHash);

        var wrongMapping = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("ui_definition", pageId, 4, artifactHash, 2));
        Assert.Null(wrongMapping);
    }

    private sealed class FakeRecordIdentityResolver(ResolvedEntityDefinition entity) : IRecordIdentityResolver
    {
        public int? RequestedVersion { get; private set; }

        public Task<ResolvedEntityDefinition> ResolvePublishedEntityAsync(
            string applicationCode,
            string entityCode,
            int? version = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedVersion = version;
            return Task.FromResult(entity);
        }

        public Task<ResolvedRelationshipDefinition> ResolvePublishedRelationshipAsync(
            string applicationCode,
            string relationshipCode,
            CancellationToken cancellationToken = default) =>
            Task.FromException<ResolvedRelationshipDefinition>(new NotSupportedException());
    }

    private sealed class FakeUiDefinitionSnapshotReader(UiDefinitionRecord? record) : IUiDefinitionSnapshotReader
    {
        public long? RequestedRevision { get; private set; }

        public Task<UiDefinitionRecord?> GetPublishedVersionAsync(
            string applicationCode,
            string pageId,
            long revision,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedRevision = revision;
            return Task.FromResult(record);
        }
    }

    private sealed class FakeStorageMappingResolver(StorageMapping mapping) : IStorageMappingResolver
    {
        public int ResolveExistingCallCount { get; private set; }

        public Task<StorageMapping> ResolveOrCompileAsync(
            ResolvedEntityDefinition entity,
            IBusinessExecutionContext context,
            CancellationToken cancellationToken = default,
            IBusinessDataTransactionScope? transaction = null) =>
            Task.FromException<StorageMapping>(new NotSupportedException());

        public Task<StorageMapping?> ResolveExistingAsync(
            ResolvedEntityDefinition entity,
            CancellationToken cancellationToken = default,
            IBusinessDataTransactionScope? transaction = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResolveExistingCallCount++;
            return Task.FromResult<StorageMapping?>(mapping);
        }
    }
}
