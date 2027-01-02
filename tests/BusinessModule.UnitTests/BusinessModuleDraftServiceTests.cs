using System.Text.Json;
using LowCodePlatform.BusinessModule.Application.Schema;
using LowCodePlatform.BusinessModule.Application.Services;
using LowCodePlatform.BusinessModule.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessModule.UnitTests;

public sealed class BusinessModuleDraftServiceTests
{
    [Fact]
    public async Task SaveDraft_ValidatesFrozenDefinitionAndPersistsExpectedNextRevision()
    {
        var repository = new FakeDraftRepository();
        var service = CreateService(repository);
        using var document = JsonDocument.Parse(Definition(
            applicationCode: "sales",
            moduleCode: "order_center",
            draftRevision: 1));

        var result = await service.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            "sales", "order_center", 1, 0, document.RootElement,
            BusinessModuleContentHasher.Compute(document.RootElement)));

        Assert.True(result.Saved);
        Assert.NotNull(result.Draft);
        Assert.Equal(1, result.Draft.DraftRevision);
        Assert.Equal(1, repository.SaveCount);
    }

    [Fact]
    public async Task SaveDraft_RejectsMismatchedIdentityOrRevisionBeforePersistence()
    {
        var repository = new FakeDraftRepository();
        var resolver = new CountingReferenceResolver();
        var schemaPath = FindRepositoryFile(Path.Combine(
            "definitions", "schemas", "remaining", "business-module-definition.schema.json"));
        var compiler = new BusinessModuleDraftCompiler(
            new JsonBusinessModuleSchemaValidator(schemaPath),
            resolver);
        var service = new BusinessModuleDraftService(repository, compiler);
        using var wrongIdentity = JsonDocument.Parse(Definition(
            applicationCode: "other_app",
            moduleCode: "order_center",
            draftRevision: 1,
            includeReference: true));

        var identityResult = await service.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            "sales", "order_center", 1, 0, wrongIdentity.RootElement,
            BusinessModuleContentHasher.Compute(wrongIdentity.RootElement)));

        using var wrongRevision = JsonDocument.Parse(Definition(
            applicationCode: "sales",
            moduleCode: "order_center",
            draftRevision: 3));
        var revisionResult = await service.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            "sales", "order_center", 1, 0, wrongRevision.RootElement,
            BusinessModuleContentHasher.Compute(wrongRevision.RootElement)));

        Assert.False(identityResult.Saved);
        Assert.False(revisionResult.Saved);
        Assert.Equal(0, repository.SaveCount);
        Assert.Equal(0, resolver.CallCount);
        Assert.All(identityResult.Diagnostics, d => Assert.Equal(
            BusinessModuleContractConstants.InvalidDefinition, d.Code));
    }

    [Fact]
    public async Task SaveDraft_RejectsContentHashMismatchBeforePersistence()
    {
        var repository = new FakeDraftRepository();
        var service = CreateService(repository);
        using var document = JsonDocument.Parse(Definition(
            applicationCode: "sales",
            moduleCode: "order_center",
            draftRevision: 1));

        var result = await service.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            "sales", "order_center", 1, 0, document.RootElement,
            "sha256:" + new string('b', 64)));

        Assert.False(result.Saved);
        Assert.Equal(0, repository.SaveCount);
    }

    [Fact]
    public async Task SaveDraft_DoesNotResolveUpstreamReferencesBeforePersistence()
    {
        var repository = new FakeDraftRepository();
        var schemaPath = FindRepositoryFile(Path.Combine(
            "definitions", "schemas", "remaining", "business-module-definition.schema.json"));
        var resolver = new CountingReferenceResolver();
        var compiler = new BusinessModuleDraftCompiler(
            new JsonBusinessModuleSchemaValidator(schemaPath),
            resolver);
        var service = new BusinessModuleDraftService(repository, compiler);
        using var document = JsonDocument.Parse(Definition(
            applicationCode: "sales",
            moduleCode: "order_center",
            draftRevision: 1,
            includeReference: true));

        var result = await service.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            "sales", "order_center", 1, 0, document.RootElement,
            BusinessModuleContentHasher.Compute(document.RootElement)));

        Assert.True(result.Saved);
        Assert.Equal(1, repository.SaveCount);
        Assert.Equal(0, resolver.CallCount);
    }

    [Fact]
    public async Task SaveDraft_DoesNotInvokeOrWaitForReferenceResolver()
    {
        var repository = new FakeDraftRepository();
        var schemaPath = FindRepositoryFile(Path.Combine(
            "definitions", "schemas", "remaining", "business-module-definition.schema.json"));
        using var cancellation = new CancellationTokenSource();
        var compiler = new BusinessModuleDraftCompiler(
            new JsonBusinessModuleSchemaValidator(schemaPath),
            new CancellingReferenceResolver(cancellation));
        var service = new BusinessModuleDraftService(repository, compiler);
        using var document = JsonDocument.Parse(Definition(
            applicationCode: "sales",
            moduleCode: "order_center",
            draftRevision: 1,
            includeReference: true));

        var result = await service.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            "sales", "order_center", 1, 0, document.RootElement,
            BusinessModuleContentHasher.Compute(document.RootElement)), cancellation.Token);

        Assert.True(result.Saved);
        Assert.False(cancellation.IsCancellationRequested);
        Assert.Equal(1, repository.SaveCount);
    }

    private static BusinessModuleDraftService CreateService(FakeDraftRepository repository)
    {
        var schemaPath = FindRepositoryFile(Path.Combine(
            "definitions", "schemas", "remaining", "business-module-definition.schema.json"));
        var compiler = new BusinessModuleDraftCompiler(
            new JsonBusinessModuleSchemaValidator(schemaPath),
            new FakeReferenceResolver());
        return new BusinessModuleDraftService(repository, compiler);
    }

    private static string Definition(string applicationCode, string moduleCode, int draftRevision, bool includeReference = false)
    {
        const string placeholder = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var references = includeReference
            ? """[{"target_type":"entity","target_code":"customer","target_version":1,"mapping_version":1,"target_artifact_hash":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]"""
            : "[]";
        var json = $$"""
        {
          "schema_version": "1.1.0",
          "application_code": "{{applicationCode}}",
          "module_code": "{{moduleCode}}",
          "name": "订单中心",
          "module_version": 1,
          "status": "Draft",
          "draft_revision": {{draftRevision}},
          "version_reference": {{references}},
          "content_hash": "{{placeholder}}",
          "updated_at": "2027-01-01T00:00:00Z"
        }
        """;
        using var document = JsonDocument.Parse(json);
        var hash = BusinessModuleContentHasher.Compute(document.RootElement);
        return json.Replace(
            $"\"content_hash\": \"{placeholder}\"",
            $"\"content_hash\": \"{hash}\"",
            StringComparison.Ordinal);
    }

    private static string FindRepositoryFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Repository file '{relativePath}' was not found.");
    }

    private sealed class CountingReferenceResolver : IBusinessModuleVersionReferenceResolver
    {
        public int CallCount { get; private set; }

        public Task<BusinessModuleResolvedReference?> ResolveExactAsync(
            string applicationCode,
            BusinessModuleVersionReference reference,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<BusinessModuleResolvedReference?>(null);
        }
    }

    private sealed class FakeReferenceResolver : IBusinessModuleVersionReferenceResolver
    {
        public Task<BusinessModuleResolvedReference?> ResolveExactAsync(
            string applicationCode,
            BusinessModuleVersionReference reference,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<BusinessModuleResolvedReference?>(null);
        }
    }

    private sealed class CancellingReferenceResolver(CancellationTokenSource cancellation)
        : IBusinessModuleVersionReferenceResolver
    {
        public Task<BusinessModuleResolvedReference?> ResolveExactAsync(
            string applicationCode,
            BusinessModuleVersionReference reference,
            CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<BusinessModuleResolvedReference?>(null);
        }
    }

    private sealed class ThrowingReferenceResolver : IBusinessModuleVersionReferenceResolver
    {
        public Task<BusinessModuleResolvedReference?> ResolveExactAsync(
            string applicationCode,
            BusinessModuleVersionReference reference,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("reference resolver unavailable");
    }

    private sealed class FakeDraftRepository : IBusinessModuleDraftRepository
    {
        public int SaveCount { get; private set; }

        public Task<BusinessModuleDraftRecord> SaveDraftAsync(
            BusinessModuleDraftWriteRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SaveCount++;
            return Task.FromResult(new BusinessModuleDraftRecord(
                Guid.NewGuid(),
                request.ApplicationCode,
                request.ModuleCode,
                request.ModuleVersion,
                "Draft",
                request.ExpectedDraftRevision + 1,
                request.Content.Clone(),
                request.ContentHash,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow));
        }

        public Task<BusinessModuleDraftRecord?> GetDraftAsync(
            string applicationCode,
            string moduleCode,
            int moduleVersion,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<BusinessModuleDraftRecord?>(null);
        }
    }
}
