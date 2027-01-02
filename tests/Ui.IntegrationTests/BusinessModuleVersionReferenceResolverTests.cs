using System.Reflection;
using System.Text.Json;
using LowCodePlatform.Api.Services;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Infrastructure.Ui;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;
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
        var resolver = CreateResolver(entityResolver, mappingResolver, new FakeUiDefinitionSnapshotReader(null));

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

        var resolvedMapping = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("storage_mapping", entityCode, 3, mappingHash, 2));
        Assert.NotNull(resolvedMapping);
        Assert.Equal("storage_mapping", resolvedMapping!.TargetType);
        Assert.Equal(mappingHash, resolvedMapping.ArtifactHash);
        Assert.Equal(2, resolvedMapping.MappingVersion);
        Assert.Equal(2, mappingResolver.ResolveExistingCallCount);

        var wrongMappingHash = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference(
                "storage_mapping", entityCode, 3,
                "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc", 2));
        Assert.Null(wrongMappingHash);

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
        var resolver = CreateResolver(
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

    [Fact]
    public async Task ResolveExactAsync_PropagatesRepositoryFailuresInsteadOfReportingMissingBindings()
    {
        var resolver = CreateResolver(
            new FakeRecordIdentityResolver(null!),
            new FakeStorageMappingResolver(null!),
            new FakeUiDefinitionSnapshotReader(null),
            operations: new FakeOperationDefinitionRepository(
                null,
                new InvalidOperationException("operation repository unavailable")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.ResolveExactAsync(
            "sales_demo",
            new BusinessModuleVersionReference(
                "operation",
                "submit_order",
                1,
                "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                1)));
    }

    [Fact]
    public async Task ResolveExactAsync_ResolvesExactPublishedQueryDefinitionWithoutLatestFallback()
    {
        const string applicationCode = "sales_demo";
        const string queryId = "sales_order_list";
        const string hash = "sha256:abababababababababababababababababababababababababababababababab";
        var applicationId = Guid.Parse("55555555-5555-4555-8555-555555555555");
        var now = DateTimeOffset.UtcNow;
        var document = new DefinitionDocument
        {
            DefinitionId = queryId,
            DefinitionType = DefinitionContractConstants.TypeQueryDefinition,
            SchemaVersion = "1.0.0",
            DefinitionVersion = 2,
            ApplicationId = applicationCode,
            Name = "Sales Order List",
            Content = JsonDocument.Parse("""{"entity":{"definition_id":"sales_order","definition_version":3}}""").RootElement.Clone()
        };
        var record = new StoredDefinitionRecord(
            Guid.NewGuid(),
            applicationId,
            applicationCode,
            queryId,
            DefinitionContractConstants.TypeQueryDefinition,
            2,
            1,
            document.SchemaVersion,
            DefinitionLifecycleStatus.Published,
            hash,
            document,
            now,
            null,
            now,
            now);
        var definitionRepository = CreateDefinitionRepository(record);
        var resolver = CreateResolver(
            new FakeRecordIdentityResolver(null!),
            new FakeStorageMappingResolver(null!),
            new FakeUiDefinitionSnapshotReader(null),
            definitions: definitionRepository);

        var resolved = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("query_definition", queryId, 2, hash, 1));

        Assert.NotNull(resolved);
        Assert.Equal("query_definition", resolved!.TargetType);
        Assert.Equal(queryId, resolved.TargetCode);
        Assert.Equal(2, resolved.TargetVersion);
        Assert.Equal(hash, resolved.ArtifactHash);
        Assert.Equal(1, resolved.MappingVersion);
        Assert.True(resolved.IsPublished);
        var capturedRepository = (FakeDefinitionRepository)(object)definitionRepository;
        Assert.Equal(applicationCode, capturedRepository.RequestedApplication);
        Assert.Equal("query_definition", capturedRepository.RequestedDefinitionType);
        Assert.Equal(queryId, capturedRepository.RequestedDefinitionId);
        Assert.Equal(2, capturedRepository.RequestedVersion);

        var wrongVersion = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("query_definition", queryId, 3, hash, 1));
        Assert.Null(wrongVersion);

        var wrongHash = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference(
                "query_definition",
                queryId,
                2,
                "sha256:cdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcd",
                1));
        Assert.Null(wrongHash);

        var wrongMapping = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("query_definition", queryId, 2, hash, 2));
        Assert.Null(wrongMapping);
    }

    [Fact]
    public async Task ResolveExactAsync_ResolvesExactPublishedRelationshipArtifactWithoutLatestFallback()
    {
        const string applicationCode = "sales_demo";
        const string relationshipCode = "customer_orders";
        const string hash = "sha256:abababababababababababababababababababababababababababababababab";
        var applicationId = Guid.Parse("44444444-4444-4444-8444-444444444444");
        var now = DateTimeOffset.UtcNow;
        var document = new DefinitionDocument
        {
            DefinitionId = relationshipCode,
            DefinitionType = DefinitionContractConstants.TypeRelationship,
            SchemaVersion = DefinitionContractConstants.CurrentSchemaVersion,
            DefinitionVersion = 2,
            ApplicationId = applicationCode,
            Name = "Customer Orders",
            Content = JsonDocument.Parse("""{"source_entity_id":"customer","target_entity_id":"sales_order"}""").RootElement.Clone()
        };
        var record = new StoredDefinitionRecord(
            Guid.NewGuid(),
            applicationId,
            applicationCode,
            relationshipCode,
            DefinitionContractConstants.TypeRelationship,
            2,
            1,
            document.SchemaVersion,
            DefinitionLifecycleStatus.Published,
            hash,
            document,
            now,
            null,
            now,
            now);
        var definitionRepository = CreateDefinitionRepository(record);
        var resolver = CreateResolver(
            new FakeRecordIdentityResolver(null!),
            new FakeStorageMappingResolver(null!),
            new FakeUiDefinitionSnapshotReader(null),
            definitions: definitionRepository);

        var resolved = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("relationship", relationshipCode, 2, hash, 1));

        Assert.NotNull(resolved);
        Assert.Equal("relationship", resolved!.TargetType);
        Assert.Equal(relationshipCode, resolved.TargetCode);
        Assert.Equal(2, resolved.TargetVersion);
        Assert.Equal(hash, resolved.ArtifactHash);
        Assert.Equal(1, resolved.MappingVersion);
        var capturedRepository = (FakeDefinitionRepository)(object)definitionRepository;
        Assert.Equal("sales_demo", capturedRepository.RequestedApplication);
        Assert.Equal("relationship", capturedRepository.RequestedDefinitionType);
        Assert.Equal(relationshipCode, capturedRepository.RequestedDefinitionId);
        Assert.Equal(2, capturedRepository.RequestedVersion);

        var wrongVersion = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("relationship", relationshipCode, 3, hash, 1));
        Assert.Null(wrongVersion);

        var wrongApplication = await resolver.ResolveExactAsync(
            "other_app",
            new BusinessModuleVersionReference("relationship", relationshipCode, 2, hash, 1));
        Assert.Null(wrongApplication);

        var wrongHash = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference(
                "relationship",
                relationshipCode,
                2,
                "sha256:cdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcd",
                1));
        Assert.Null(wrongHash);
    }

    [Fact]
    public async Task ResolveExactAsync_SupportsExactPublishedOperationBepAndWorkflowReferences()
    {
        const string applicationCode = "sales_demo";
        const string hash = "sha256:ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff";
        var applicationId = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var operation = new OperationDefinitionRecord
        {
            Id = Guid.NewGuid(),
            DefinitionId = Guid.NewGuid(),
            ApplicationDbId = applicationId,
            OperationId = "submit_order",
            Version = 2,
            Status = "published",
            ContentHash = hash
        };
        var bep = new BepDefinitionRecord(
            Guid.NewGuid(), applicationId, applicationCode, "order_approval", 3,
            "published", "1.0.0", hash, null, DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow);
        var workflow = new WorkflowDefinitionRecord
        {
            Id = Guid.NewGuid(),
            ApplicationDbId = applicationId,
            WorkflowId = "order_review",
            Version = 4,
            Status = "published",
            ContentHash = hash
        };

        var operationRepository = new FakeOperationDefinitionRepository(operation);
        var bepRepository = new FakeBepDefinitionRepository(bep);
        var workflowRepository = new FakeWorkflowDefinitionRepository(workflow);
        var resolver = CreateResolver(
            new FakeRecordIdentityResolver(null!),
            new FakeStorageMappingResolver(null!),
            new FakeUiDefinitionSnapshotReader(null),
            operationRepository,
            bepRepository,
            workflowRepository);

        var operationResult = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("operation", "submit_order", 2, hash, 1));
        var bepResult = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("bep", "order_approval", 3, hash, 1));
        var workflowResult = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("workflow", "order_review", 4, hash, 1));

        Assert.NotNull(operationResult);
        Assert.Equal("operation", operationResult!.TargetType);
        Assert.Equal(2, operationResult.TargetVersion);
        Assert.Equal(1, operationResult.MappingVersion);
        Assert.NotNull(bepResult);
        Assert.Equal("bep", bepResult!.TargetType);
        Assert.Equal(3, bepResult.TargetVersion);
        Assert.NotNull(workflowResult);
        Assert.Equal("workflow", workflowResult!.TargetType);
        Assert.Equal(4, workflowResult.TargetVersion);
        Assert.Equal(2, operationRepository.RequestedVersion);
        Assert.Equal(3, bepRepository.RequestedVersion);
        Assert.Equal(4, workflowRepository.RequestedVersion);

        var wrongVersion = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("workflow", "order_review", 5, hash, 1));
        Assert.Null(wrongVersion);
        var wrongHash = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("operation", "submit_order", 2,
                "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", 1));
        Assert.Null(wrongHash);
        var unsupportedMappingVersion = await resolver.ResolveExactAsync(
            applicationCode,
            new BusinessModuleVersionReference("bep", "order_approval", 3, hash, 2));
        Assert.Null(unsupportedMappingVersion);
    }

    private static BusinessModuleVersionReferenceResolver CreateResolver(
        IRecordIdentityResolver entities,
        IStorageMappingResolver mappings,
        IUiDefinitionSnapshotReader uiDefinitions,
        IOperationDefinitionRepository? operations = null,
        IBepDefinitionRepository? beps = null,
        IWorkflowDefinitionRepository? workflows = null,
        IDefinitionRepository? definitions = null) =>
        new(
            entities,
            mappings,
            uiDefinitions,
            definitions ?? CreateDefinitionRepository(null),
            operations ?? new FakeOperationDefinitionRepository(null),
            beps ?? new FakeBepDefinitionRepository(null),
            workflows ?? new FakeWorkflowDefinitionRepository(null));

    private static IDefinitionRepository CreateDefinitionRepository(StoredDefinitionRecord? record)
    {
        var repository = DispatchProxy.Create<IDefinitionRepository, FakeDefinitionRepository>();
        ((FakeDefinitionRepository)(object)repository).PublishedRecord = record;
        return repository;
    }

    public class FakeDefinitionRepository : DispatchProxy
    {
        public StoredDefinitionRecord? PublishedRecord { get; set; }
        public string? RequestedApplication { get; private set; }
        public string? RequestedDefinitionType { get; private set; }
        public string? RequestedDefinitionId { get; private set; }
        public int? RequestedVersion { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IDefinitionRepository.GetPublishedAsync))
            {
                if (args is { Length: > 3 })
                {
                    RequestedApplication = args[0] as string;
                    RequestedDefinitionType = args[1] as string;
                    RequestedDefinitionId = args[2] as string;
                    if (args[3] is int version)
                    {
                        RequestedVersion = version;
                    }
                }

                return Task.FromResult(PublishedRecord);
            }

            throw new NotSupportedException($"Unexpected Definition repository call: {targetMethod?.Name}");
        }
    }

    private sealed class FakeOperationDefinitionRepository(
        OperationDefinitionRecord? record,
        Exception? exception = null)
        : IOperationDefinitionRepository
    {
        public int? RequestedVersion { get; private set; }

        public Task<OperationDefinitionRecord?> GetPublishedAsync(
            string applicationCode, string operationId, int? version,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedVersion = version;
            return exception is null
                ? Task.FromResult(record)
                : Task.FromException<OperationDefinitionRecord?>(exception);
        }

        public Task<OperationDefinitionRecord?> GetCurrentAsync(
            string applicationCode, string operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult<OperationDefinitionRecord?>(null);

        public Task<OperationDefinitionRecord> RegisterDraftAsync(
            string applicationCode, OperationDefinitionDocument document, Guid? createdBy,
            CancellationToken cancellationToken = default) =>
            Task.FromException<OperationDefinitionRecord>(new NotSupportedException());

        public Task<OperationDefinitionRecord> PublishAsync(
            string applicationCode, string operationId, Guid? operatorId,
            CancellationToken cancellationToken = default) =>
            Task.FromException<OperationDefinitionRecord>(new NotSupportedException());
    }

    private sealed class FakeBepDefinitionRepository(BepDefinitionRecord? record) : IBepDefinitionRepository
    {
        public int? RequestedVersion { get; private set; }

        public Task<BepDefinitionRecord> RegisterDraftAsync(
            string applicationCode, BepDefinitionDocument document, Guid? createdBy,
            CancellationToken cancellationToken = default) =>
            Task.FromException<BepDefinitionRecord>(new NotSupportedException());

        public Task<BepDefinitionRecord> PublishAsync(
            string applicationCode, string bepId, int version, Guid? operatorId,
            CancellationToken cancellationToken = default) =>
            Task.FromException<BepDefinitionRecord>(new NotSupportedException());

        public Task<BepDefinitionRecord?> GetPublishedAsync(
            string applicationCode, string bepId, int? version,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedVersion = version;
            return Task.FromResult(record);
        }
    }

    private sealed class FakeWorkflowDefinitionRepository(WorkflowDefinitionRecord? record)
        : IWorkflowDefinitionRepository
    {
        public int? RequestedVersion { get; private set; }

        public Task<WorkflowDefinitionRecord> RegisterDraftAsync(
            string applicationCode, WorkflowDefinitionDocument document, Guid? createdBy,
            CancellationToken cancellationToken = default) =>
            Task.FromException<WorkflowDefinitionRecord>(new NotSupportedException());

        public Task<WorkflowDefinitionRecord> PublishAsync(
            string applicationCode, string workflowId, int version, Guid? operatorId,
            CancellationToken cancellationToken = default) =>
            Task.FromException<WorkflowDefinitionRecord>(new NotSupportedException());

        public Task<WorkflowDefinitionRecord?> GetPublishedAsync(
            string applicationCode, string workflowId, int? version,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedVersion = version;
            return Task.FromResult(record);
        }

        public Task<WorkflowDefinitionRecord?> GetPublishedByApplicationIdAsync(
            Guid applicationId, string workflowId, int? version,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<WorkflowDefinitionRecord?>(null);

        public Task<WorkflowDefinitionRecord?> GetLatestAsync(
            string applicationCode, string workflowId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<WorkflowDefinitionRecord?>(null);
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
