using System.Text.Json;
using LowCodePlatform.Api.Services;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;
using Xunit;

namespace LowCodePlatform.Ui.IntegrationTests;

public sealed class QueryBindingRuntimeTests
{
    [Fact]
    public async Task ExecuteAsync_CompilesPinnedQueryAndReturnsCompleteBindingSnapshot()
    {
        var fixture = CreateFixture();
        var runtime = fixture.CreateRuntime();
        using var request = JsonDocument.Parse($$"""
            {
              "query_id": "sales_order_list",
              "query_version": 2,
              "module_publication_id": "{{fixture.Publication.PublicationId:D}}",
              "parameters": { "status": "open" },
              "pagination": { "page": 2, "page_size": 25 }
            }
            """);

        var result = await runtime.ExecuteAsync(
            fixture.ApplicationCode,
            request.RootElement,
            CreatePrincipal());

        Assert.NotNull(result.BindingSnapshot);
        Assert.Equal("sales_order_list", result.BindingSnapshot!.QueryId);
        Assert.Equal(2, result.BindingSnapshot.QueryVersion);
        Assert.Equal(fixture.Query.ContentHash, result.BindingSnapshot.QueryContentHash);
        Assert.Equal("sales_order", result.BindingSnapshot.EntityId);
        Assert.Equal(3, result.BindingSnapshot.EntityVersion);
        Assert.Equal(fixture.Entity.ContentHash, result.BindingSnapshot.EntityContentHash);
        Assert.StartsWith("sha256:", result.BindingSnapshot.FieldSnapshotHash);
        Assert.Equal(fixture.Publication.PublicationId, result.BindingSnapshot.ModulePublicationId);

        var compiled = fixture.QueryRuntime.LastRequest;
        Assert.NotNull(compiled);
        Assert.Equal(2, compiled!.Value.GetProperty("query_version").GetInt32());
        Assert.Equal(3, compiled.Value.GetProperty("source").GetProperty("entity_version").GetInt32());
        Assert.Equal("order_no", compiled.Value.GetProperty("projection")[0].GetProperty("field_id").GetString());
        Assert.Equal("open", compiled.Value.GetProperty("filter").GetProperty("conditions")[0].GetProperty("value").GetString());
        Assert.Equal(2, compiled.Value.GetProperty("pagination").GetProperty("page").GetInt32());
        Assert.Equal(25, compiled.Value.GetProperty("pagination").GetProperty("page_size").GetInt32());
    }

    [Fact]
    public async Task ExecuteAsync_RejectsUndeclaredParameters()
    {
        var fixture = CreateFixture();
        var runtime = fixture.CreateRuntime();
        using var request = JsonDocument.Parse($$"""
            {
              "query_id": "sales_order_list",
              "query_version": 2,
              "module_publication_id": "{{fixture.Publication.PublicationId:D}}",
              "parameters": { "unexpected": "open" }
            }
            """);

        var exception = await Assert.ThrowsAsync<QueryException>(() => runtime.ExecuteAsync(
            fixture.ApplicationCode,
            request.RootElement,
            CreatePrincipal()));

        Assert.Equal(QueryErrorCodes.QueryParameterUndeclared, exception.Code);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsQueryNotReferencedByModulePublication()
    {
        var fixture = CreateFixture(includeQueryBinding: false);
        var runtime = fixture.CreateRuntime();
        using var request = JsonDocument.Parse($$"""
            {
              "query_id": "sales_order_list",
              "query_version": 2,
              "module_publication_id": "{{fixture.Publication.PublicationId:D}}"
            }
            """);

        var exception = await Assert.ThrowsAsync<QueryException>(() => runtime.ExecuteAsync(
            fixture.ApplicationCode,
            request.RootElement,
            CreatePrincipal()));

        Assert.Equal(QueryErrorCodes.QueryBindingNotInModulePublication, exception.Code);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsMissingRequiredParameter()
    {
        var fixture = CreateFixture(requiredParameter: true);
        var runtime = fixture.CreateRuntime();
        using var request = JsonDocument.Parse($$"""
            {
              "query_id": "sales_order_list",
              "query_version": 2,
              "module_publication_id": "{{fixture.Publication.PublicationId:D}}"
            }
            """);

        var exception = await Assert.ThrowsAsync<QueryException>(() => runtime.ExecuteAsync(
            fixture.ApplicationCode,
            request.RootElement,
            CreatePrincipal()));

        Assert.Equal(QueryErrorCodes.QueryParameterMissing, exception.Code);
    }

    private static PrincipalContext CreatePrincipal() =>
        new(
            Guid.Parse("11111111-1111-4111-8111-111111111111"),
            "query-binding-test",
            "Query Binding Test",
            null,
            ["sales"],
            []);

    private static Fixture CreateFixture(bool includeQueryBinding = true, bool requiredParameter = false)
    {
        const string applicationCode = "sales_demo";
        const string queryId = "sales_order_list";
        const string queryHash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string entityHash = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var appDbId = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var publicationId = Guid.Parse("33333333-3333-4333-8333-333333333333");
        var now = DateTimeOffset.UtcNow;

        using var entityContentDocument = JsonDocument.Parse("""
            {
              "fields": [
                { "field_id": "order_no", "type": "string", "required": true },
                { "field_id": "status", "type": "string", "required": false }
              ]
            }
            """);
        using var queryContentDocument = JsonDocument.Parse($$"""
            {
              "entity": {
                "definition_id": "sales_order",
                "definition_version": 3,
                "content_hash": "{{entityHash}}"
              },
              "projection": ["order_no"],
              "filter": {
                "operator": "and",
                "conditions": [
                  {
                    "field_id": "status",
                    "operator": "eq",
                    "parameter": "status",
                    "required": {{(requiredParameter ? "true" : "false")}}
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
                { "name": "status", "type": "string", "required": {{(requiredParameter ? "true" : "false")}} }
              ],
              "compiler_version": "bqm-1.0.0",
              "runtime_version": "bqm-1.0.0"
            }
            """);

        var entityDocument = new DefinitionDocument
        {
            DefinitionId = "sales_order",
            DefinitionType = DefinitionContractConstants.TypeEntity,
            SchemaVersion = "1.0.0",
            DefinitionVersion = 3,
            ApplicationId = applicationCode,
            Name = "Sales Order",
            Content = entityContentDocument.RootElement.Clone()
        };
        var queryDocument = new DefinitionDocument
        {
            DefinitionId = queryId,
            DefinitionType = DefinitionContractConstants.TypeQueryDefinition,
            SchemaVersion = "1.0.0",
            DefinitionVersion = 2,
            ApplicationId = applicationCode,
            Name = "Sales Order List",
            Content = queryContentDocument.RootElement.Clone()
        };

        var entity = new StoredDefinitionRecord(
            Guid.NewGuid(), appDbId, applicationCode, "sales_order", DefinitionContractConstants.TypeEntity,
            3, 2, "1.0.0", DefinitionLifecycleStatus.Published, entityHash, entityDocument,
            now, null, now, now);
        var query = new StoredDefinitionRecord(
            Guid.NewGuid(), appDbId, applicationCode, queryId, DefinitionContractConstants.TypeQueryDefinition,
            2, 1, "1.0.0", DefinitionLifecycleStatus.Published, queryHash, queryDocument,
            now, null, now, now);

        var binding = includeQueryBinding
            ? $$"""{"target_type":"query_definition","target_code":"{{queryId}}","target_version":2,"target_artifact_hash":"{{queryHash}}","mapping_version":1}"""
            : """{"target_type":"entity","target_code":"sales_order","target_version":3,"target_artifact_hash":"sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc","mapping_version":1}""";
        using var snapshotDocument = JsonDocument.Parse($$"""{"bindings":[{{binding}}]}""");
        var publication = new BusinessModulePublishedSnapshotRecord(
            publicationId,
            applicationCode,
            "sales_module",
            1,
            "1.0.0",
            "business-module-1.0.0",
            "sha256:dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd",
            "sha256:eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee",
            snapshotDocument.RootElement.Clone(),
            now,
            null);

        var definitions = new FakeDefinitionRepository(entity, query);
        var publications = new FakeBusinessModulePublicationRepository(publication);
        var queryRuntime = new FakeQueryRuntime();
        return new Fixture(applicationCode, entity, query, publication, definitions, publications, queryRuntime);
    }

    private sealed record Fixture(
        string ApplicationCode,
        StoredDefinitionRecord Entity,
        StoredDefinitionRecord Query,
        BusinessModulePublishedSnapshotRecord Publication,
        FakeDefinitionRepository Definitions,
        FakeBusinessModulePublicationRepository Publications,
        FakeQueryRuntime QueryRuntime)
    {
        public QueryBindingRuntime CreateRuntime() =>
            new(Definitions, Publications, QueryRuntime);
    }

    private sealed class FakeDefinitionRepository(
        StoredDefinitionRecord entity,
        StoredDefinitionRecord query) : IDefinitionRepository
    {
        public Task<StoredDefinitionRecord?> GetPublishedAsync(
            string applicationId,
            string definitionType,
            string definitionId,
            int version,
            CancellationToken cancellationToken = default)
        {
            var result = definitionType == DefinitionContractConstants.TypeEntity
                ? entity
                : definitionType == DefinitionContractConstants.TypeQueryDefinition
                    ? query
                    : null;
            return Task.FromResult<StoredDefinitionRecord?>(
                result is not null
                && result.ApplicationId == applicationId
                && result.DefinitionId == definitionId
                && result.Version == version
                    ? result
                    : null);
        }

        public Task<StoredDefinitionRecord?> GetAsync(string applicationId, string definitionType, string definitionId, int? version = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StoredDefinitionRecord?> GetByDbIdAsync(Guid definitionDbId, int? version = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StoredDefinitionRecord?> GetLatestPublishedAsync(string applicationId, string definitionType, string definitionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoredDefinitionRecord>> ListLatestPublishedAsync(string applicationId, string? definitionType = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoredDefinitionRecord>> ListAsync(string applicationId, string? definitionType = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoredDefinitionRecord>> ListVersionsAsync(string applicationId, string definitionType, string definitionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StoredDefinitionRecord> CreateAsync(DefinitionDocument definition, string contentHash, Guid? createdBy, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StoredDefinitionRecord> CreateVersionAsync(DefinitionDocument definition, int expectedBaseVersion, string contentHash, Guid? createdBy, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StoredDefinitionRecord> UpdateStatusAsync(string applicationId, string definitionType, string definitionId, int version, string targetStatus, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StoredDefinitionRecord> PublishWithComputedSnapshotAsync(string applicationId, string definitionType, string definitionId, int version, ComputedDefinitionSnapshotWriteRequest? snapshot, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ComputedDefinitionSnapshotRecord?> GetComputedDefinitionSnapshotAsync(string applicationId, string entityId, int version, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ComputedDefinitionSnapshotRecord?> GetComputedDefinitionSnapshotByIdAsync(Guid snapshotId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoredDefinitionRecord>> ImportPackageAtomicAsync(ApplicationRecord application, IReadOnlyList<(DefinitionDocument Document, string ContentHash)> definitions, Guid? createdBy, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeBusinessModulePublicationRepository(
        BusinessModulePublishedSnapshotRecord publication) : IBusinessModulePublicationRepository
    {
        public Task<BusinessModulePublishedSnapshotRecord?> GetPublicationAsync(Guid publicationId, CancellationToken cancellationToken = default) =>
            Task.FromResult<BusinessModulePublishedSnapshotRecord?>(publication.PublicationId == publicationId ? publication : null);

        public Task<BusinessModulePublishedSnapshotRecord> PublishAsync(BusinessModulePublicationWriteRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BusinessModuleActivationPointerRecord> ActivateAsync(string applicationCode, string moduleCode, Guid publicationId, long expectedActivationRevision, Guid? activatedBy, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<BusinessModulePublishedSnapshotRecord>> ListPublicationsAsync(string applicationCode, string moduleCode, int limit = BusinessModuleContractConstants.MaxPublicationHistoryItems, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BusinessModuleActivationPointerRecord?> GetActivationAsync(string applicationCode, string moduleCode, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BusinessModuleActivePublicationRecord?> ResolveActivePublicationAsync(string applicationCode, string moduleCode, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeQueryRuntime : IQueryRuntime
    {
        public JsonElement? LastRequest { get; private set; }

        public Task<QueryResultPage> QueryAsync(
            string applicationCode,
            JsonElement rawRequest,
            PrincipalContext principal,
            CancellationToken cancellationToken = default)
        {
            LastRequest = rawRequest.Clone();
            return Task.FromResult(new QueryResultPage([], 1, 20, 0));
        }

        public Task<AggregateQueryResult> AggregateAsync(
            string applicationCode,
            JsonElement rawRequest,
            PrincipalContext principal,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AggregateQueryResult([], 0));
    }
}
