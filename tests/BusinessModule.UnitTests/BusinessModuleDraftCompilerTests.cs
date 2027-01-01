using System.Text.Json;
using LowCodePlatform.BusinessModule.Application.Schema;
using LowCodePlatform.BusinessModule.Application.Services;
using LowCodePlatform.BusinessModule.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessModule.UnitTests;

public sealed class BusinessModuleDraftCompilerTests
{
    [Fact]
    public async Task CompilePreview_ValidatesExactPublishedBindingsAndReturnsDeterministicArtifact()
    {
        var reference = new BusinessModuleVersionReference(
            "entity",
            "sales_order",
            2,
            "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            1);
        var resolver = new FakeReferenceResolver(reference);
        var compiler = CreateCompiler(resolver);
        using var document = JsonDocument.Parse(Draft([reference]));

        var first = await compiler.CompilePreviewAsync(document.RootElement);
        var second = await compiler.CompilePreviewAsync(document.RootElement);

        Assert.True(first.IsValid);
        Assert.Empty(first.Diagnostics);
        Assert.NotNull(first.ArtifactHash);
        Assert.NotNull(first.Artifact);
        Assert.Equal(first.ArtifactHash, second.ArtifactHash);
        Assert.Equal(first.Artifact!.Value.GetProperty("bindings").GetArrayLength(), 1);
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
        var compiler = CreateCompiler(new FakeReferenceResolver(null));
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
            2);
        var compiler = CreateCompiler(new FakeReferenceResolver(requested, mismatched));
        using var document = JsonDocument.Parse(Draft([requested]));

        var result = await compiler.ValidateDraftAsync(document.RootElement);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessModuleContractConstants.ArtifactHashMismatch);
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
          "schema_version": "1.0.0",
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
        var compiler = CreateCompiler(new FakeReferenceResolver(null));
        using var document = JsonDocument.Parse(json);

        var result = await compiler.ValidateDraftAsync(document.RootElement);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, diagnostic =>
            diagnostic.Code == BusinessModuleContractConstants.InvalidDefinition);
    }

    private static BusinessModuleDraftCompiler CreateCompiler(FakeReferenceResolver resolver) =>
        new(CreateSchemaValidator(), resolver);

    private static JsonBusinessModuleSchemaValidator CreateSchemaValidator()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(
                directory.FullName,
                "definitions",
                "schemas",
                "remaining",
                "business-module-definition.schema.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return new JsonBusinessModuleSchemaValidator(Path.Combine(
            directory!.FullName,
            "definitions",
            "schemas",
            "remaining",
            "business-module-definition.schema.json"));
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
        return $$"""
        {
          "schema_version": "1.0.0",
          "application_code": "sales",
          "module_code": "order_center",
          "name": "订单中心",
          "module_version": 1,
          "status": "{{status}}",
          "draft_revision": 1,
          "version_reference": [{{refs}}],
          "content_hash": "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
          "updated_at": "2027-01-01T00:00:00Z"
        }
        """;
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
