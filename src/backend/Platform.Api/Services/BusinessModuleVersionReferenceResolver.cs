using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.Infrastructure.Ui;

namespace LowCodePlatform.Api.Services;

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
    private readonly IUiDefinitionSnapshotReader _uiDefinitions;

    public BusinessModuleVersionReferenceResolver(
        IRecordIdentityResolver entities,
        IStorageMappingResolver mappings,
        IUiDefinitionSnapshotReader uiDefinitions)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _mappings = mappings ?? throw new ArgumentNullException(nameof(mappings));
        _uiDefinitions = uiDefinitions ?? throw new ArgumentNullException(nameof(uiDefinitions));
    }

    public async Task<BusinessModuleResolvedReference?> ResolveExactAsync(
        string applicationCode,
        BusinessModuleVersionReference reference,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentNullException.ThrowIfNull(reference);
        cancellationToken.ThrowIfCancellationRequested();

        if (reference.TargetVersion < 1
            || reference.MappingVersion < 1
            || string.IsNullOrWhiteSpace(reference.TargetCode)
            || string.IsNullOrWhiteSpace(reference.TargetArtifactHash))
        {
            return null;
        }

        if (string.Equals(reference.TargetType, "ui_definition", StringComparison.Ordinal))
        {
            // UI Definition references use the versioned publication adapter ABI v1.
            if (reference.MappingVersion != 1)
                return null;

            UiDefinitionRecord? uiDefinition;
            try
            {
                uiDefinition = await _uiDefinitions.GetPublishedVersionAsync(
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

            if (uiDefinition is null
                || !string.Equals(uiDefinition.PageId, reference.TargetCode, StringComparison.Ordinal)
                || !string.Equals(uiDefinition.Status, "published", StringComparison.Ordinal)
                || uiDefinition.Revision != reference.TargetVersion
                || !string.Equals(uiDefinition.ContentHash, reference.TargetArtifactHash, StringComparison.Ordinal))
            {
                return null;
            }

            return new BusinessModuleResolvedReference(
                reference.TargetType,
                reference.TargetCode,
                reference.TargetVersion,
                uiDefinition.ContentHash,
                1,
                IsPublished: true);
        }

        if (!string.Equals(reference.TargetType, "entity", StringComparison.Ordinal))
            return null;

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
