using System.Text.Json;

namespace LowCodePlatform.Definition.Contracts;

/// <summary>
/// Write payload for the immutable computed-definition artifact created in the same database
/// transaction as the owning entity version's Published transition.
/// </summary>
public sealed record ComputedDefinitionSnapshotWriteRequest(
    Guid SnapshotId,
    string SchemaVersion,
    string SnapshotHash,
    JsonElement Snapshot);

public sealed record ComputedDefinitionSnapshotRecord(
    Guid SnapshotId,
    Guid DefinitionVersionId,
    string ApplicationId,
    string EntityId,
    int DefinitionVersion,
    string SchemaVersion,
    string SnapshotHash,
    JsonElement Snapshot,
    DateTimeOffset CreatedAt);
