namespace LowCodePlatform.BusinessData.Application.Services;

/// <summary>
/// Resolves the stable <c>definition.definition.id</c> master UUID for a definition code.
/// A-1's <see cref="LowCodePlatform.Definition.Contracts.StoredDefinitionRecord.Id"/> identifies the
/// definition <em>version</em> row, while A-2 tables (<c>business_record.entity_id</c>,
/// <c>storage_mapping.entity_id</c>, <c>record_relation.relationship_id</c>) reference the definition
/// master row. The runtime prefers this lookup when registered and falls back to the stored record id.
/// </summary>
public interface IDefinitionIdentityLookup
{
    Task<Guid?> GetDefinitionMasterIdAsync(
        string applicationCode,
        string definitionType,
        string definitionCode,
        CancellationToken cancellationToken = default);
}
