using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessModule.Contracts;

namespace LowCodePlatform.Platform.Api.Services;

/// <summary>
/// Resolves only exact published entity references whose already-provisioned storage mapping
/// matches the requested mapping version. It is deliberately read-only: validation and
/// compile-preview never provision storage or fall back to a newer definition/mapping.
/// Unsupported artifact types remain unresolved until their own adapters are registered.
/// </summary>
public sealed class BusinessModuleVersionReferenceResolver : IBusinessModuleVersionReferenceResolver
{
    private readonly IRecordIdentityResolver _entities;
    private readonly IStorageMappingResolver _mappings;

    public BusinessModuleVersionReferenceResolver(
        IRecordIdentityResolver entities,
        IStorageMappingResolver mappings)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _mappings = mappings ?? throw new ArgumentNullException(nameof(mappings));
    }

    public async Task<BusinessModuleResolvedReference?> ResolveExactAsync(
        string applicationCode,
        BusinessModuleVersionReference reference,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentNullException.ThrowIfNull(reference);
        cancellationToken.ThrowIfCancellationRequested();

        if (!string.Equals(reference.TargetType, "entity", StringComparison.Ordinal)
            || reference.TargetVersion < 1
            || reference.MappingVersion < 1
            || string.IsNullOrWhiteSpace(reference.TargetCode)
            || string.IsNullOrWhiteSpace(reference.TargetArtifactHash))
        {
            return null;
        }

        ResolvedEntityDefinition entity;
        try
        {
            entity = await _entities.ResolvePublishedEntityAsync(
                applicationCode,
                reference.TargetCode,
                reference.TargetVersion,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }

        if (entity.ApplicationDbId == Guid.Empty
            || !string.Equals(entity.ApplicationCode, applicationCode, StringComparison.Ordinal)
            || !string.Equals(entity.EntityCode, reference.TargetCode, StringComparison.Ordinal)
            || entity.DefinitionVersion != reference.TargetVersion
            || !string.Equals(entity.Status, "published", StringComparison.Ordinal)
            || !string.Equals(entity.EntityRecord.ContentHash, reference.TargetArtifactHash, StringComparison.Ordinal)
            || entity.EntityRecord.Version != reference.TargetVersion
            || !string.Equals(entity.EntityRecord.Status, "published", StringComparison.Ordinal))
        {
            return null;
        }

        StorageMapping? mapping;
        try
        {
            mapping = await _mappings.ResolveExistingAsync(
                entity,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }

        if (mapping is null
            || mapping.Status != StorageMappingStatus.Active
            || mapping.ApplicationId != entity.ApplicationDbId
            || mapping.EntityId != entity.EntityDbId
            || !string.Equals(mapping.EntityCode, entity.EntityCode, StringComparison.Ordinal)
            || mapping.DefinitionVersion != reference.TargetVersion
            || mapping.MappingVersion != reference.MappingVersion)
        {
            return null;
        }

        return new BusinessModuleResolvedReference(
            reference.TargetType,
            reference.TargetCode,
            reference.TargetVersion,
            entity.EntityRecord.ContentHash,
            mapping.MappingVersion,
            IsPublished: true);
    }
}
