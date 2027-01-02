using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.Infrastructure.Ui;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Workflow.Application.Abstractions;

namespace LowCodePlatform.Api.Services;

/// <summary>
/// Resolves exact published BusinessModule references using read-only, domain-owned ports.
/// Entity/storage mappings are verified as one pinned pair; Relationship, UI, Operation,
/// BEP and Workflow artifacts are verified by exact immutable version and content hash. This resolver never
/// provisions storage, reads drafts, or falls back to a newer version. Unsupported artifact
/// types remain unresolved until their own adapters are registered.
/// </summary>
public sealed class BusinessModuleVersionReferenceResolver : IBusinessModuleVersionReferenceResolver
{
    private readonly IRecordIdentityResolver _entities;
    private readonly IStorageMappingResolver _mappings;
    private readonly IUiDefinitionSnapshotReader _uiDefinitions;
    private readonly IDefinitionRepository _definitions;
    private readonly IOperationDefinitionRepository _operations;
    private readonly IBepDefinitionRepository _beps;
    private readonly IWorkflowDefinitionRepository _workflows;

    public BusinessModuleVersionReferenceResolver(
        IRecordIdentityResolver entities,
        IStorageMappingResolver mappings,
        IUiDefinitionSnapshotReader uiDefinitions,
        IDefinitionRepository definitions,
        IOperationDefinitionRepository operations,
        IBepDefinitionRepository beps,
        IWorkflowDefinitionRepository workflows)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _mappings = mappings ?? throw new ArgumentNullException(nameof(mappings));
        _uiDefinitions = uiDefinitions ?? throw new ArgumentNullException(nameof(uiDefinitions));
        _definitions = definitions ?? throw new ArgumentNullException(nameof(definitions));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _beps = beps ?? throw new ArgumentNullException(nameof(beps));
        _workflows = workflows ?? throw new ArgumentNullException(nameof(workflows));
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

            var uiDefinition = await _uiDefinitions.GetPublishedVersionAsync(
                applicationCode,
                reference.TargetCode,
                reference.TargetVersion,
                cancellationToken).ConfigureAwait(false);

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

        // These definition families have no storage mapping. mapping_version=1 pins
        // their resolver adapter contract, while target_version pins the immutable artifact.
        if (string.Equals(reference.TargetType, "query_definition", StringComparison.Ordinal))
        {
            if (reference.MappingVersion != 1)
                return null;

            var query = await _definitions.GetPublishedAsync(
                applicationCode,
                DefinitionContractConstants.TypeQueryDefinition,
                reference.TargetCode,
                reference.TargetVersion,
                cancellationToken).ConfigureAwait(false);
            return query is not null
                && query.ApplicationDbId != Guid.Empty
                && string.Equals(query.ApplicationId, applicationCode, StringComparison.Ordinal)
                && string.Equals(query.DefinitionType, DefinitionContractConstants.TypeQueryDefinition, StringComparison.Ordinal)
                && string.Equals(query.DefinitionId, reference.TargetCode, StringComparison.Ordinal)
                && query.Version == reference.TargetVersion
                && string.Equals(query.Status, DefinitionLifecycleStatus.Published, StringComparison.Ordinal)
                && string.Equals(query.ContentHash, reference.TargetArtifactHash, StringComparison.Ordinal)
                    ? new BusinessModuleResolvedReference(
                        "query_definition",
                        query.DefinitionId,
                        query.Version,
                        query.ContentHash,
                        1,
                        IsPublished: true)
                    : null;
        }

        if (string.Equals(reference.TargetType, "relationship", StringComparison.Ordinal))
        {
            if (reference.MappingVersion != 1)
                return null;

            var relationship = await _definitions.GetPublishedAsync(
                applicationCode,
                "relationship",
                reference.TargetCode,
                reference.TargetVersion,
                cancellationToken).ConfigureAwait(false);
            return relationship is not null
                && relationship.ApplicationDbId != Guid.Empty
                && string.Equals(relationship.ApplicationId, applicationCode, StringComparison.Ordinal)
                && string.Equals(relationship.DefinitionType, "relationship", StringComparison.Ordinal)
                && string.Equals(relationship.DefinitionId, reference.TargetCode, StringComparison.Ordinal)
                && relationship.Version == reference.TargetVersion
                && string.Equals(relationship.Status, "published", StringComparison.Ordinal)
                && string.Equals(relationship.ContentHash, reference.TargetArtifactHash, StringComparison.Ordinal)
                    ? new BusinessModuleResolvedReference("relationship", relationship.DefinitionId,
                        relationship.Version, relationship.ContentHash, 1, IsPublished: true)
                    : null;
        }

        if (string.Equals(reference.TargetType, "operation", StringComparison.Ordinal))
        {
            if (reference.MappingVersion != 1)
                return null;

            var operation = await _operations.GetPublishedAsync(
                applicationCode,
                reference.TargetCode,
                reference.TargetVersion,
                cancellationToken).ConfigureAwait(false);
            return operation is not null
                && operation.ApplicationDbId != Guid.Empty
                && string.Equals(operation.OperationId, reference.TargetCode, StringComparison.Ordinal)
                && operation.Version == reference.TargetVersion
                && string.Equals(operation.Status, "published", StringComparison.Ordinal)
                && string.Equals(operation.ContentHash, reference.TargetArtifactHash, StringComparison.Ordinal)
                    ? new BusinessModuleResolvedReference("operation", operation.OperationId, operation.Version,
                        operation.ContentHash, 1, IsPublished: true)
                    : null;
        }

        if (string.Equals(reference.TargetType, "bep", StringComparison.Ordinal))
        {
            if (reference.MappingVersion != 1)
                return null;

            var bep = await _beps.GetPublishedAsync(
                applicationCode,
                reference.TargetCode,
                reference.TargetVersion,
                cancellationToken).ConfigureAwait(false);
            return bep is not null
                && bep.ApplicationDbId != Guid.Empty
                && string.Equals(bep.ApplicationCode, applicationCode, StringComparison.Ordinal)
                && string.Equals(bep.BepId, reference.TargetCode, StringComparison.Ordinal)
                && bep.Version == reference.TargetVersion
                && string.Equals(bep.Status, "published", StringComparison.Ordinal)
                && string.Equals(bep.ContentHash, reference.TargetArtifactHash, StringComparison.Ordinal)
                    ? new BusinessModuleResolvedReference("bep", bep.BepId, bep.Version,
                        bep.ContentHash, 1, IsPublished: true)
                    : null;
        }

        if (string.Equals(reference.TargetType, "workflow", StringComparison.Ordinal))
        {
            if (reference.MappingVersion != 1)
                return null;

            var workflow = await _workflows.GetPublishedAsync(
                applicationCode,
                reference.TargetCode,
                reference.TargetVersion,
                cancellationToken).ConfigureAwait(false);
            return workflow is not null
                && workflow.ApplicationDbId != Guid.Empty
                && string.Equals(workflow.WorkflowId, reference.TargetCode, StringComparison.Ordinal)
                && workflow.Version == reference.TargetVersion
                && string.Equals(workflow.Status, "published", StringComparison.Ordinal)
                && string.Equals(workflow.ContentHash, reference.TargetArtifactHash, StringComparison.Ordinal)
                    ? new BusinessModuleResolvedReference("workflow", workflow.WorkflowId, workflow.Version,
                        workflow.ContentHash, 1, IsPublished: true)
                    : null;
        }

        var isStorageMapping = string.Equals(reference.TargetType, "storage_mapping", StringComparison.Ordinal);
        if (!isStorageMapping && !string.Equals(reference.TargetType, "entity", StringComparison.Ordinal))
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
        catch (BusinessDataException exception) when (exception.HttpStatusCode == 404)
        {
            // RecordIdentityResolver reports missing/unpublished exact entities as
            // BusinessDataException(404). Convert only this expected absence to a
            // validation diagnostic; infrastructure and other domain failures propagate.
            return null;
        }
        catch (DefinitionDomainException exception) when (exception.HttpStatusCode == 404)
        {
            // A missing application is likewise an unresolved binding at this boundary.
            return null;
        }

        if (entity.ApplicationDbId == Guid.Empty
            || !string.Equals(entity.ApplicationCode, applicationCode, StringComparison.Ordinal)
            || !string.Equals(entity.EntityCode, reference.TargetCode, StringComparison.Ordinal)
            || entity.DefinitionVersion != reference.TargetVersion
            || !string.Equals(entity.Status, "published", StringComparison.Ordinal)
            || (!isStorageMapping
                && !string.Equals(entity.EntityRecord.ContentHash, reference.TargetArtifactHash, StringComparison.Ordinal))
            || entity.EntityRecord.Version != reference.TargetVersion
            || !string.Equals(entity.EntityRecord.Status, "published", StringComparison.Ordinal))
        {
            return null;
        }

        var mapping = await _mappings.ResolveExistingAsync(
            entity,
            cancellationToken).ConfigureAwait(false);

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

        var resolvedArtifactHash = isStorageMapping ? mapping.MappingHash : entity.EntityRecord.ContentHash;
        if (!string.Equals(resolvedArtifactHash, reference.TargetArtifactHash, StringComparison.Ordinal))
            return null;

        return new BusinessModuleResolvedReference(
            reference.TargetType,
            reference.TargetCode,
            reference.TargetVersion,
            resolvedArtifactHash,
            mapping.MappingVersion,
            IsPublished: true);
    }
}
