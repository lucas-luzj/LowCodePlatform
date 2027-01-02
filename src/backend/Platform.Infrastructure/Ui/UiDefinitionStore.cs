using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Infrastructure.Ui;

/// <summary>
/// PostgreSQL-backed store for <c>ui.ui_definition</c> with revision-based optimistic concurrency.
/// All SQL is parameterized; content is persisted as JSONB with a canonical SHA-256 content hash.
/// </summary>
public sealed class UiDefinitionStore : IUiDefinitionSnapshotReader
{
    private const string RecordColumns =
        "page_id, revision, status, schema_version, content::text, content_hash, created_at, updated_at";

    private const string QualifiedRecordColumns =
        "d.page_id, d.revision, d.status, d.schema_version, d.content::text, d.content_hash, d.created_at, d.updated_at";

    private readonly PostgresConnectionFactory _connections;
    private readonly UiDefinitionValidator _validator;

    public UiDefinitionStore(PostgresConnectionFactory connections, UiDefinitionValidator validator)
    {
        _connections = connections;
        _validator = validator;
    }

    public async Task<UiDefinitionRecord?> GetAsync(
        string applicationCode,
        string pageId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"""
            SELECT {QualifiedRecordColumns}
            FROM ui.ui_definition d
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code AND d.page_id = @page_id
            """,
            connection);
        command.Parameters.AddWithValue("application_code", applicationCode);
        command.Parameters.AddWithValue("page_id", pageId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return ReadRecord(reader);
    }

    /// <summary>
    /// Runtime read: returns only an explicitly published definition. Draft, missing or
    /// unpublished rows return <c>null</c> so callers can apply the unified
    /// <c>UI_DEFINITION_NOT_PUBLISHED</c> semantics without leaking existence.
    /// </summary>
    public async Task<UiDefinitionRecord?> GetPublishedAsync(
        string applicationCode,
        string pageId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"""
            SELECT {QualifiedRecordColumns}
            FROM ui.ui_definition d
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code
              AND d.page_id = @page_id
              AND d.status = 'published'
            """,
            connection);
        command.Parameters.AddWithValue("application_code", applicationCode);
        command.Parameters.AddWithValue("page_id", pageId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return ReadRecord(reader);
    }

    /// <summary>
    /// Returns one exact immutable published revision. This never falls back to the current row,
    /// a newer revision, or the latest published revision.
    /// </summary>
    public async Task<UiDefinitionRecord?> GetPublishedVersionAsync(
        string applicationCode,
        string pageId,
        long revision,
        CancellationToken cancellationToken = default)
    {
        if (revision < 1)
            return null;

        await using var connection = await _connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT page_id, revision, schema_version, content::text, content_hash, published_at
            FROM ui.ui_definition_publication
            WHERE application_id = (
                SELECT id FROM definition.application WHERE application_code = @application_code
            )
              AND page_id = @page_id
              AND revision = @revision
            """,
            connection);
        command.Parameters.AddWithValue("application_code", applicationCode);
        command.Parameters.AddWithValue("page_id", pageId);
        command.Parameters.AddWithValue("revision", revision);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        var contentText = reader.GetString(3);
        using var document = JsonDocument.Parse(contentText);
        var publishedAt = reader.GetFieldValue<DateTimeOffset>(5);
        return new UiDefinitionRecord(
            reader.GetString(0),
            reader.GetInt64(1),
            "published",
            reader.GetString(2),
            document.RootElement.Clone(),
            reader.GetString(4),
            publishedAt,
            publishedAt);
    }

    /// <summary>
    /// Runtime read strictly scoped by resolved <paramref name="applicationId"/>: returns only an
    /// explicitly published definition and cannot return a row from another application.
    /// </summary>
    public async Task<UiDefinitionRecord?> GetPublishedByApplicationIdAsync(
        Guid applicationId,
        string pageId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            $"""
            SELECT {QualifiedRecordColumns}
            FROM ui.ui_definition d
            WHERE d.application_id = @application_id
              AND d.page_id = @page_id
              AND d.status = 'published'
            """,
            connection);
        command.Parameters.AddWithValue("application_id", applicationId);
        command.Parameters.AddWithValue("page_id", pageId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return ReadRecord(reader);
    }

    /// <summary>
    /// Explicitly publishes the current revision of a saved definition. This is a transitional
    /// publish gate (not an immutable published artifact): the stored revision is re-validated,
    /// <c>expected_revision</c> is checked under a row lock, and any later save resets the row
    /// to <c>draft</c>. Re-publishing the same revision is idempotent.
    /// </summary>
    public async Task<UiDefinitionRecord> PublishAsync(
        string applicationCode,
        string pageId,
        long expectedRevision,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var applicationId = await ResolveApplicationIdAsync(connection, transaction, applicationCode, cancellationToken)
            .ConfigureAwait(false);

        Guid existingId;
        long currentRevision;
        string schemaVersion;
        string contentText;
        string contentHash;
        await using (var lockCommand = new NpgsqlCommand(
                         """
                         SELECT id, revision, schema_version, content::text, content_hash
                         FROM ui.ui_definition
                         WHERE application_id = @application_id AND page_id = @page_id
                         FOR UPDATE
                         """,
                         connection,
                         transaction))
        {
            lockCommand.Parameters.AddWithValue("application_id", applicationId);
            lockCommand.Parameters.AddWithValue("page_id", pageId);
            await using var reader = await lockCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new UiDefinitionException(
                    UiErrorCodes.DefinitionNotFound,
                    $"UI definition '{pageId}' was not found in application '{applicationCode}'.",
                    404);
            }

            existingId = reader.GetGuid(0);
            currentRevision = reader.GetInt64(1);
            schemaVersion = reader.GetString(2);
            contentText = reader.GetString(3);
            contentHash = reader.GetString(4);
        }

        if (expectedRevision != currentRevision)
        {
            throw new UiRevisionConflictException(currentRevision);
        }

        // Publishing must re-validate the exact stored revision: a definition that no longer
        // passes validation (e.g. stored before a validator change) must never be published.
        using (var contentDocument = JsonDocument.Parse(contentText))
        {
            var validation = _validator.Validate(contentDocument.RootElement);
            if (!validation.Valid)
            {
                throw new UiDefinitionValidationException(validation.Diagnostics);
            }

            var content = contentDocument.RootElement;
            if (!content.TryGetProperty("application_id", out var definitionApplication)
                || definitionApplication.ValueKind != JsonValueKind.String
                || !string.Equals(definitionApplication.GetString(), applicationCode, StringComparison.Ordinal)
                || !content.TryGetProperty("page_id", out var definitionPage)
                || definitionPage.ValueKind != JsonValueKind.String
                || !string.Equals(definitionPage.GetString(), pageId, StringComparison.Ordinal))
            {
                throw new UiDefinitionException(
                    UiErrorCodes.DefinitionInvalid,
                    "Stored UI definition application_id and page_id do not match its publication identity.",
                    409);
            }

            var canonical = UiJsonCanonicalizer.Canonicalize(content);
            var recalculatedHash = "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
                .ToLowerInvariant();
            if (!string.Equals(recalculatedHash, contentHash, StringComparison.Ordinal))
            {
                throw new UiDefinitionException(
                    UiErrorCodes.DefinitionInvalid,
                    "Stored UI definition content hash does not match its canonical content.",
                    409);
            }
        }

        await using (var snapshotInsert = new NpgsqlCommand(
                         """
                         INSERT INTO ui.ui_definition_publication (
                             id, application_id, page_id, revision, schema_version,
                             content, content_hash, published_by)
                         VALUES (
                             @id, @application_id, @page_id, @revision, @schema_version,
                             @content::jsonb, @content_hash, @published_by)
                         ON CONFLICT (application_id, page_id, revision) DO NOTHING
                         """,
                         connection,
                         transaction))
        {
            snapshotInsert.Parameters.AddWithValue("id", Guid.NewGuid());
            snapshotInsert.Parameters.AddWithValue("application_id", applicationId);
            snapshotInsert.Parameters.AddWithValue("page_id", pageId);
            snapshotInsert.Parameters.AddWithValue("revision", currentRevision);
            snapshotInsert.Parameters.AddWithValue("schema_version", schemaVersion);
            snapshotInsert.Parameters.AddWithValue("content", contentText);
            snapshotInsert.Parameters.AddWithValue("content_hash", contentHash);
            snapshotInsert.Parameters.AddWithValue("published_by", operatorId);
            await snapshotInsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var verifySnapshot = new NpgsqlCommand(
                         """
                         SELECT schema_version, content_hash, content::text
                         FROM ui.ui_definition_publication
                         WHERE application_id = @application_id
                           AND page_id = @page_id
                           AND revision = @revision
                         """,
                         connection,
                         transaction))
        {
            verifySnapshot.Parameters.AddWithValue("application_id", applicationId);
            verifySnapshot.Parameters.AddWithValue("page_id", pageId);
            verifySnapshot.Parameters.AddWithValue("revision", currentRevision);
            await using var reader = await verifySnapshot.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                || !string.Equals(reader.GetString(0), schemaVersion, StringComparison.Ordinal)
                || !string.Equals(reader.GetString(1), contentHash, StringComparison.Ordinal)
                || !string.Equals(reader.GetString(2), contentText, StringComparison.Ordinal))
            {
                throw new UiDefinitionException(
                    UiErrorCodes.DefinitionInvalid,
                    "An immutable UI publication snapshot already exists for this revision with different content.",
                    409);
            }
        }

        await using (var updateCommand = new NpgsqlCommand(
                         $"""
                         UPDATE ui.ui_definition
                         SET status = 'published',
                             updated_at = now(),
                             updated_by = @operator_id
                         WHERE id = @id AND revision = @expected_revision
                         RETURNING {RecordColumns}
                         """,
                         connection,
                         transaction))
        {
            updateCommand.Parameters.AddWithValue("id", existingId);
            updateCommand.Parameters.AddWithValue("expected_revision", expectedRevision);
            updateCommand.Parameters.AddWithValue("operator_id", operatorId);

            var record = await ExecuteRecordCommandAsync(updateCommand, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return record;
        }
    }

    public async Task<IReadOnlyList<UiDefinitionListItem>> ListAsync(
        string applicationCode,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var applicationId = await ResolveApplicationIdAsync(connection, null, applicationCode, cancellationToken)
            .ConfigureAwait(false);

        await using var command = new NpgsqlCommand(
            """
            SELECT page_id, revision, status, updated_at
            FROM ui.ui_definition
            WHERE application_id = @application_id
            ORDER BY page_id ASC
            """,
            connection);
        command.Parameters.AddWithValue("application_id", applicationId);

        var items = new List<UiDefinitionListItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(new UiDefinitionListItem(
                reader.GetString(0),
                reader.GetInt64(1),
                reader.GetString(2),
                reader.GetFieldValue<DateTimeOffset>(3)));
        }

        return items;
    }

    public async Task<UiDefinitionRecord> SaveAsync(
        string applicationCode,
        string pageId,
        long baseRevision,
        JsonElement definition,
        Guid operatorId,
        CancellationToken cancellationToken = default)
    {
        var validation = _validator.Validate(definition);
        if (!validation.Valid)
        {
            throw new UiDefinitionValidationException(validation.Diagnostics);
        }

        if (!definition.TryGetProperty("application_id", out var definitionApplication)
            || definitionApplication.ValueKind != JsonValueKind.String
            || !string.Equals(definitionApplication.GetString(), applicationCode, StringComparison.Ordinal)
            || !definition.TryGetProperty("page_id", out var definitionPage)
            || definitionPage.ValueKind != JsonValueKind.String
            || !string.Equals(definitionPage.GetString(), pageId, StringComparison.Ordinal))
        {
            throw new UiDefinitionException(
                UiErrorCodes.DefinitionInvalid,
                "UI definition application_id and page_id must match the management route identity.",
                400);
        }

        var canonical = UiJsonCanonicalizer.Canonicalize(definition);
        var contentHash = "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
        var contentText = definition.GetRawText();
        var schemaVersion = definition.TryGetProperty("schema_version", out var schemaVersionElement)
            && schemaVersionElement.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(schemaVersionElement.GetString())
            ? schemaVersionElement.GetString()!
            : "1.0.0";

        await using var connection = await _connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var applicationId = await ResolveApplicationIdAsync(connection, transaction, applicationCode, cancellationToken)
            .ConfigureAwait(false);

        Guid? existingId = null;
        long currentRevision = 0;
        await using (var lockCommand = new NpgsqlCommand(
                         """
                         SELECT id, revision
                         FROM ui.ui_definition
                         WHERE application_id = @application_id AND page_id = @page_id
                         FOR UPDATE
                         """,
                         connection,
                         transaction))
        {
            lockCommand.Parameters.AddWithValue("application_id", applicationId);
            lockCommand.Parameters.AddWithValue("page_id", pageId);
            await using var reader = await lockCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                existingId = reader.GetGuid(0);
                currentRevision = reader.GetInt64(1);
            }
        }

        if (existingId is null)
        {
            if (baseRevision != 0)
            {
                throw new UiRevisionConflictException(0);
            }

            var newId = Guid.NewGuid();
            await using var insertCommand = new NpgsqlCommand(
                $"""
                INSERT INTO ui.ui_definition
                    (id, application_id, page_id, revision, status, schema_version, content, content_hash,
                     created_at, created_by, updated_at, updated_by)
                VALUES
                    (@id, @application_id, @page_id, 1, 'draft', @schema_version, @content, @content_hash,
                     now(), @operator_id, now(), @operator_id)
                RETURNING {RecordColumns}
                """,
                connection,
                transaction);
            insertCommand.Parameters.AddWithValue("id", newId);
            insertCommand.Parameters.AddWithValue("application_id", applicationId);
            insertCommand.Parameters.AddWithValue("page_id", pageId);
            insertCommand.Parameters.AddWithValue("schema_version", schemaVersion);
            insertCommand.Parameters.Add(new NpgsqlParameter("content", NpgsqlDbType.Jsonb) { Value = contentText });
            insertCommand.Parameters.AddWithValue("content_hash", contentHash);
            insertCommand.Parameters.AddWithValue("operator_id", operatorId);

            var record = await ExecuteRecordCommandAsync(insertCommand, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return record;
        }

        if (baseRevision != currentRevision)
        {
            throw new UiRevisionConflictException(currentRevision);
        }

        await using (var updateCommand = new NpgsqlCommand(
                         $"""
                         UPDATE ui.ui_definition
                         SET revision = revision + 1,
                             status = 'draft',
                             schema_version = @schema_version,
                             content = @content,
                             content_hash = @content_hash,
                             updated_at = now(),
                             updated_by = @operator_id
                         WHERE id = @id AND revision = @expected_revision
                         RETURNING {RecordColumns}
                         """,
                         connection,
                         transaction))
        {
            updateCommand.Parameters.AddWithValue("id", existingId.Value);
            updateCommand.Parameters.AddWithValue("expected_revision", currentRevision);
            updateCommand.Parameters.AddWithValue("schema_version", schemaVersion);
            updateCommand.Parameters.Add(new NpgsqlParameter("content", NpgsqlDbType.Jsonb) { Value = contentText });
            updateCommand.Parameters.AddWithValue("content_hash", contentHash);
            updateCommand.Parameters.AddWithValue("operator_id", operatorId);

            var record = await ExecuteRecordCommandAsync(updateCommand, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return record;
        }
    }

    public UiValidationResult Validate(JsonElement definition) => _validator.Validate(definition);

    public UiPreviewResult CompilePreview(JsonElement definition, string pageId, long revision)
    {
        var validation = _validator.Validate(definition);
        if (!validation.Valid)
        {
            return new UiPreviewResult(
                Valid: false,
                Diagnostics: validation.Diagnostics,
                Preview: false,
                Mock: false,
                PageId: pageId,
                Revision: revision,
                PlanVersion: "1.0",
                Definition: definition);
        }

        return new UiPreviewResult(
            Valid: true,
            Diagnostics: validation.Diagnostics
                .Append(new UiDiagnostic(
                    Severity: "warning",
                    Code: UiDiagnosticCodes.PreviewNotCompiled,
                    Path: "$",
                    Message: "Definition validation succeeded, but this endpoint does not generate a RenderPlan." ))
                .ToArray(),
            Preview: false,
            Mock: false,
            PageId: pageId,
            Revision: revision,
            PlanVersion: "1.0",
            Definition: definition);
    }

    public async Task<IReadOnlyList<UiComponentReference>> FindComponentReferencesAsync(
        string componentId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _connections.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT page_id, revision, content::text FROM ui.ui_definition ORDER BY page_id ASC",
            connection);

        var matches = new List<UiComponentReference>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var pageId = reader.GetString(0);
            var revision = reader.GetInt64(1);
            var contentText = reader.GetString(2);
            using var document = JsonDocument.Parse(contentText);
            if (ContainsComponentReference(document.RootElement, componentId))
            {
                matches.Add(new UiComponentReference(pageId, revision));
            }
        }

        return matches;
    }

    private static bool ContainsComponentReference(JsonElement element, string componentId)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (string.Equals(property.Name, "component_id", StringComparison.Ordinal)
                        && property.Value.ValueKind == JsonValueKind.String
                        && string.Equals(property.Value.GetString(), componentId, StringComparison.Ordinal))
                    {
                        return true;
                    }

                    if (ContainsComponentReference(property.Value, componentId))
                    {
                        return true;
                    }
                }

                return false;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (ContainsComponentReference(item, componentId))
                    {
                        return true;
                    }
                }

                return false;
            default:
                return false;
        }
    }

    private static async Task<Guid> ResolveApplicationIdAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string applicationCode,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT id FROM definition.application WHERE application_code = @application_code",
            connection,
            transaction);
        command.Parameters.AddWithValue("application_code", applicationCode);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is Guid applicationId)
        {
            return applicationId;
        }

        throw new UiDefinitionException(
            UiErrorCodes.ApplicationNotFound,
            $"Application '{applicationCode}' was not found.",
            404);
    }

    private static async Task<UiDefinitionRecord> ExecuteRecordCommandAsync(
        NpgsqlCommand command,
        CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("UI definition write did not return a row.");
        }

        return ReadRecord(reader);
    }

    private static UiDefinitionRecord ReadRecord(NpgsqlDataReader reader)
    {
        var contentText = reader.GetString(4);
        using var document = JsonDocument.Parse(contentText);
        return new UiDefinitionRecord(
            reader.GetString(0),
            reader.GetInt64(1),
            reader.GetString(2),
            reader.GetString(3),
            document.RootElement.Clone(),
            reader.GetString(5),
            reader.GetFieldValue<DateTimeOffset>(6),
            reader.GetFieldValue<DateTimeOffset>(7));
    }
}
