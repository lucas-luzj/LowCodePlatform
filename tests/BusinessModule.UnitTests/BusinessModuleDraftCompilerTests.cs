using System.Text.Json;
using LowCodePlatform.BusinessModule.Application.Schema;
using LowCodePlatform.BusinessModule.Application.Services;
using LowCodePlatform.BusinessModule.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessModule.UnitTests;

public sealed class BusinessModuleDraftCompilerTests
{
    [Fact]
    public void SchemaValidator_AcceptsAndRejectsEveryFrozenDefinitionVector()
    {
        var vectorsPath = FindRepositoryFile(Path.Combine(
            "definitions", "schemas", "remaining", "vectors", "business-module-definition.vectors.json"));
        using var vectorsDocument = JsonDocument.Parse(File.ReadAllText(vectorsPath));
        var validator = CreateSchemaValidator();

        foreach (var vector in vectorsDocument.RootElement.GetProperty("vectors").EnumerateArray())
        {
            var name = vector.GetProperty("name").GetString();
            var expected = vector.GetProperty("expected").GetString();
            var instance = vector.GetProperty("instance");
            var diagnostics = validator.Validate(instance);

            Assert.True(
                string.Equals(expected, "valid", StringComparison.Ordinal)
                    ? diagnostics.Count == 0
                    : diagnostics.Count > 0,
                $"Frozen BusinessModuleDefinition vector '{name}' did not match expected '{expected}'.");
        }
    }

    [Fact]
    public async Task CompilePreview_ValidatesExactPublishedBindingsAndReturnsDeterministicArtifact()
    {
        var firstReference = new BusinessModuleVersionReference(
            "entity",
            "sales_order",
            2,
            "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            1);
        var secondReference = new BusinessModuleVersionReference(
            "query_definition",
            "sales_order_list",
            3,
            "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
            2);
        var resolver = new FakeReferenceResolver(firstReference, secondReference);
        var compiler = CreateCompiler(resolver);
        using var firstDocument = JsonDocument.Parse(Draft([firstReference, secondReference]));
        using var reorderedDocument = JsonDocument.Parse(Draft([secondReference, firstReference]));

        var first = await compiler.CompilePreviewAsync(firstDocument.RootElement);
        var repeated = await compiler.CompilePreviewAsync(firstDocument.RootElement);
        var reordered = await compiler.CompilePreviewAsync(reorderedDocument.RootElement);

        Assert.True(
            first.IsValid,
            string.Join(" | ", first.Diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message} ({diagnostic.TargetRef})")));
        Assert.Empty(first.Diagnostics);
        Assert.NotNull(first.ArtifactHash);
        Assert.NotNull(first.Artifact);
        Assert.Equal(first.ArtifactHash, repeated.ArtifactHash);
        Assert.NotEqual(first.ArtifactHash, reordered.ArtifactHash);
        var bindings = first.Artifact!.Value.GetProperty("bindings");
        Assert.Equal(2, bindings.GetArrayLength());
        Assert.Equal("entity", bindings[0].GetProperty("target_type").GetString());
        Assert.Equal("query_definition", bindings[1].GetProperty("target_type").GetString());
    }

    [Fact]
    public async Task ValidateDraft_RejectsUnresolvedOrUnpublishedExactBindingWithoutFallback()
    {
        var reference = new BusinessModuleVersionReference(
            "entity",
            "sales_order",
            2,
            "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            1);
        var compiler = CreateCompiler(new FakeReferenceResolver());
        using var document = JsonDocument.Parse(Draft([reference]));

        var result = await compiler.ValidateDraftAsync(document.RootElement);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessModuleContractConstants.BindingUnresolvable);
    }

    [Fact]
    public async Task ValidateDraft_RejectsArtifactHashAndMappingVersionDrift()
    {
        var requested = new BusinessModuleVersionReference(
            "entity",
            "sales_order",
            2,
            "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            1);
        var mismatched = new BusinessModuleVersionReference(
            "entity",
            "sales_order",
            2,
            "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
            1);
        var compiler = CreateCompiler(new FakeReferenceResolver(mismatched));
        using var document = JsonDocument.Parse(Draft([requested]));

        var result = await compiler.ValidateDraftAsync(document.RootElement);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessModuleContractConstants.ArtifactHashMismatch);

        var mappingMismatch = new BusinessModuleVersionReference(
            "entity",
            "sales_order",
            2,
            requested.TargetArtifactHash,
            2);
        var mappingCompiler = CreateCompiler(new FakeReferenceResolver(mappingMismatch));
        var mappingResult = await mappingCompiler.ValidateDraftAsync(document.RootElement);
        Assert.False(mappingResult.IsValid);
        Assert.Contains(mappingResult.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessModuleContractConstants.BindingUnresolvable);
    }

    [Fact]
    public async Task ValidateDraft_PropagatesResolverInfrastructureFailuresAndCancellation()
    {
        var reference = new BusinessModuleVersionReference(
            "entity",
            "sales_order",
            2,
            "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            1);
        using var document = JsonDocument.Parse(Draft([reference]));
        var compiler = new BusinessModuleDraftCompiler(
            CreateSchemaValidator(),
            new ThrowingReferenceResolver());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => compiler.ValidateDraftAsync(document.RootElement));

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CreateCompiler(new FakeReferenceResolver(reference))
                .ValidateDraftAsync(document.RootElement, cancellation.Token));
    }

    [Fact]
    public async Task ValidateDraft_RejectsDuplicateBindingsAndNonDraftStatus()
    {
        var reference = new BusinessModuleVersionReference(
            "entity",
            "sales_order",
            2,
            "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            1);
        var compiler = CreateCompiler(new FakeReferenceResolver(reference));
        using var duplicate = JsonDocument.Parse(Draft([reference, reference]));
        using var published = JsonDocument.Parse(Draft([], status: "Published"));

        var duplicateResult = await compiler.ValidateDraftAsync(duplicate.RootElement);
        var publishedResult = await compiler.ValidateDraftAsync(published.RootElement);

        Assert.False(duplicateResult.IsValid);
        Assert.Contains(duplicateResult.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessModuleContractConstants.BindingUnresolvable);
        Assert.False(publishedResult.IsValid);
        Assert.Contains(publishedResult.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessModuleContractConstants.InvalidDefinition);
    }

    [Fact]
    public async Task ValidateDraft_RejectsLatestAndInvalidSchemaReferences()
    {
        const string json = """
        {
          "schema_version": "1.1.0",
          "application_code": "sales",
          "module_code": "order_center",
          "name": "订单中心",
          "module_version": 1,
          "status": "Draft",
          "draft_revision": 1,
          "version_reference": [
            {
              "target_type": "entity",
              "target_code": "sales_order",
              "target_version": "latest",
              "target_artifact_hash": "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
              "mapping_version": 1
            }
          ],
          "content_hash": "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
          "updated_at": "2027-01-01T00:00:00Z"
        }
        """;
        var compiler = CreateCompiler(new FakeReferenceResolver((BusinessModuleVersionReference?)null));
        using var document = JsonDocument.Parse(json);

        var result = await compiler.ValidateDraftAsync(document.RootElement);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessModuleContractConstants.InvalidDefinition);
    }

    private static BusinessModuleDraftCompiler CreateCompiler(FakeReferenceResolver resolver) =>
        new(CreateSchemaValidator(), resolver);

    private static JsonBusinessModuleSchemaValidator CreateSchemaValidator() =>
        new(FindRepositoryFile(Path.Combine(
            "definitions", "schemas", "remaining", "business-module-definition.schema.json")));

    private static string FindRepositoryFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Repository file '{relativePath}' was not found from the test output directory.");
    }

    private static string Draft(
        IReadOnlyList<BusinessModuleVersionReference> references,
        string status = "Draft")
    {
        var refs = string.Join(",", references.Select(reference => $$"""
            {
              "target_type": "{{reference.TargetType}}",
              "target_code": "{{reference.TargetCode}}",
              "target_version": {{reference.TargetVersion}},
              "target_artifact_hash": "{{reference.TargetArtifactHash}}",
              "mapping_version": {{reference.MappingVersion}}
            }
            """));
        const string placeholder = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var json = $$"""
        {
          "schema_version": "1.1.0",
          "application_code": "sales",
          "module_code": "order_center",
          "name": "订单中心",
          "module_version": 1,
          "status": "{{status}}",
          "draft_revision": 1,
          "version_reference": [{{refs}}],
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

    private sealed class ThrowingReferenceResolver : IBusinessModuleVersionReferenceResolver
    {
        public Task<BusinessModuleResolvedReference?> ResolveExactAsync(
            string applicationCode,
            BusinessModuleVersionReference reference,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("resolver infrastructure failure");
    }

    private sealed class FakeReferenceResolver(params BusinessModuleVersionReference?[] results)
        : IBusinessModuleVersionReferenceResolver
    {
        public Task<BusinessModuleResolvedReference?> ResolveExactAsync(
            string applicationCode,
            BusinessModuleVersionReference reference,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = results.FirstOrDefault(candidate =>
                candidate is not null
                && candidate.TargetType == reference.TargetType
                && candidate.TargetCode == reference.TargetCode);
            return Task.FromResult(result is null
                ? null
                : new BusinessModuleResolvedReference(
                    result.TargetType,
                    result.TargetCode,
                    result.TargetVersion,
                    result.TargetArtifactHash,
                    result.MappingVersion,
                    IsPublished: true));
        }
    }
}
