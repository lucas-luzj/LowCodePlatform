using LowCodePlatform.Workflow.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Workflow.IntegrationTests.Security;

public sealed class WorkflowDefinitionImmutabilityTests : IAsyncLifetime
{
    private const string IntegrityViolationSqlState = "23000";

    private readonly WorkflowTestDatabase _database = new();
    private Guid _applicationId;
    private Guid _otherApplicationId;
    private Guid _creatorId;

    public Task InitializeAsync() => _database.InitializeAsync(GetType());

    public Task DisposeAsync() => _database.DisposeAsync();

    [PostgresFact]
    public async Task M01_PublishedWorkflow_AllImmutableFieldMutationsAndDelete_AreRejected()
    {
        await SeedBaseAsync();
        var id = await InsertWorkflowAsync("wf_immutable", 1, "published");

        string[] setClauses =
        [
            "content = content || '{\"tampered\": true}'::jsonb",
            "content_hash = 'sha256:tampered'",
            "version = version + 1",
            "workflow_id = 'wf_tampered'",
            "created_by = gen_random_uuid()",
            "published_at = published_at + interval '1 second'",
            "schema_version = '9.9.9'",
            "application_id = @other_application_id",
            "id = gen_random_uuid()",
            "status = 'draft'",
            "status = 'published'"
        ];

        foreach (var clause in setClauses)
        {
            await AssertWorkflowMutationRejectedAsync(
                $"UPDATE workflow.definition SET {clause} WHERE id = @id",
                id);
        }

        await AssertWorkflowMutationRejectedAsync(
            "DELETE FROM workflow.definition WHERE id = @id",
            id);

        var row = await GetWorkflowRowAsync(id);
        Assert.NotNull(row);
        Assert.Equal("published", row!.Status);
        Assert.Equal("sha256:original", row.ContentHash);
        Assert.Equal(1, row.Version);
        Assert.Equal("wf_immutable", row.WorkflowId);
        Assert.Equal(_creatorId, row.CreatedBy);
        Assert.NotNull(row.PublishedAt);
    }

    [PostgresFact]
    public async Task M02_PublishedWorkflow_OnlyStatusDeprecationAllowed_ThenImmutable()
    {
        await SeedBaseAsync();
        var id = await InsertWorkflowAsync("wf_deprecate", 1, "published");

        // Transition combined with a content change must be rejected.
        await AssertWorkflowMutationRejectedAsync(
            "UPDATE workflow.definition SET status = 'deprecated', content = content || '{\"changed\": true}'::jsonb WHERE id = @id",
            id);

        await ExecuteAsync(
            "UPDATE workflow.definition SET status = 'deprecated' WHERE id = @id",
            ("id", id));

        var deprecated = await GetWorkflowRowAsync(id);
        Assert.NotNull(deprecated);
        Assert.Equal("deprecated", deprecated!.Status);

        await AssertWorkflowMutationRejectedAsync(
            "UPDATE workflow.definition SET content = content || '{\"tampered\": true}'::jsonb WHERE id = @id",
            id);
        await AssertWorkflowMutationRejectedAsync(
            "UPDATE workflow.definition SET content_hash = 'sha256:tampered' WHERE id = @id",
            id);
        await AssertWorkflowMutationRejectedAsync(
            "UPDATE workflow.definition SET status = 'published' WHERE id = @id",
            id);
        await AssertWorkflowMutationRejectedAsync(
            "DELETE FROM workflow.definition WHERE id = @id",
            id);

        var after = await GetWorkflowRowAsync(id);
        Assert.NotNull(after);
        Assert.Equal("deprecated", after!.Status);
        Assert.Equal("sha256:original", after.ContentHash);
    }

    [PostgresFact]
    public async Task M03_DraftWorkflow_CanBeUpdatedAndDeleted()
    {
        await SeedBaseAsync();
        var id = await InsertWorkflowAsync("wf_draft", 1, "draft");

        await ExecuteAsync(
            """
            UPDATE workflow.definition
            SET content = content || '{"edited": true}'::jsonb,
                content_hash = 'sha256:edited'
            WHERE id = @id
            """,
            ("id", id));

        var row = await GetWorkflowRowAsync(id);
        Assert.NotNull(row);
        Assert.Equal("draft", row!.Status);
        Assert.Equal("sha256:edited", row.ContentHash);
        Assert.Contains("edited", row.ContentJson, StringComparison.Ordinal);

        await ExecuteAsync("DELETE FROM workflow.definition WHERE id = @id", ("id", id));
        Assert.Null(await GetWorkflowRowAsync(id));
    }

    [PostgresFact]
    public async Task M04_Migration009_ReExecution_IsIdempotentAndTriggersRemainEnforced()
    {
        await SeedBaseAsync();
        var migrationSql = await File.ReadAllTextAsync(
            Path.Combine(FindMigrationsDirectory(), "009_bep_workflow_definition_immutability.sql"));

        await _database.ExecuteSqlAsync(migrationSql);
        await _database.ExecuteSqlAsync(migrationSql);

        Assert.True(await TriggerExistsAsync("operation", "bep_definition", "trg_bep_definition_immutable"));
        Assert.True(await TriggerExistsAsync("workflow", "definition", "trg_workflow_definition_immutable"));

        var id = await InsertWorkflowAsync("wf_after_rerun", 1, "published");
        await AssertWorkflowMutationRejectedAsync(
            "UPDATE workflow.definition SET content = '{\"tampered\": true}'::jsonb WHERE id = @id",
            id);
        await AssertWorkflowMutationRejectedAsync(
            "DELETE FROM workflow.definition WHERE id = @id",
            id);
    }

    private async Task SeedBaseAsync()
    {
        _applicationId = await InsertApplicationAsync("wf_immut_app_" + Guid.NewGuid().ToString("N"));
        _otherApplicationId = await InsertApplicationAsync("wf_immut_other_" + Guid.NewGuid().ToString("N"));
        _creatorId = Guid.NewGuid();
    }

    private async Task<Guid> InsertApplicationAsync(string applicationCode)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(
            """
            INSERT INTO definition.application (id, application_code, display_name)
            VALUES (@id, @code, @name)
            """,
            ("id", id),
            ("code", applicationCode),
            ("name", applicationCode));
        return id;
    }

    private async Task<Guid> InsertWorkflowAsync(string workflowId, int version, string status)
    {
        var id = Guid.NewGuid();
        var publishedAt = status == "draft" ? (object?)DBNull.Value : DateTimeOffset.UtcNow;
        await ExecuteAsync(
            """
            INSERT INTO workflow.definition
                (id, application_id, workflow_id, version, status, schema_version, content, content_hash,
                 created_at, created_by, published_at)
            VALUES
                (@id, @application_id, @workflow_id, @version, @status, '1.0.0', '{"id":"x"}'::jsonb,
                 'sha256:original', now(), @created_by, @published_at)
            """,
            ("id", id),
            ("application_id", _applicationId),
            ("workflow_id", workflowId),
            ("version", version),
            ("status", status),
            ("created_by", _creatorId),
            ("published_at", publishedAt));
        return id;
    }

    private async Task AssertWorkflowMutationRejectedAsync(string sql, Guid id)
    {
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("other_application_id", _otherApplicationId);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(IntegrityViolationSqlState, exception.SqlState);
    }

    private async Task ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private async Task<WorkflowRow?> GetWorkflowRowAsync(Guid id)
    {
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT status, content_hash, version, workflow_id, created_by, published_at, content::text
            FROM workflow.definition
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return new WorkflowRow(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetGuid(4),
            reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
            reader.GetString(6));
    }

    private async Task<bool> TriggerExistsAsync(string schema, string table, string triggerName)
    {
        await using var connection = await _database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT EXISTS (
                SELECT 1
                FROM pg_trigger tg
                JOIN pg_class t ON t.oid = tg.tgrelid
                JOIN pg_namespace n ON n.oid = t.relnamespace
                WHERE n.nspname = @schema
                  AND t.relname = @table
                  AND tg.tgname = @trigger
                  AND NOT tg.tgisinternal
            )
            """,
            connection);
        command.Parameters.AddWithValue("schema", schema);
        command.Parameters.AddWithValue("table", table);
        command.Parameters.AddWithValue("trigger", triggerName);
        return (bool)(await command.ExecuteScalarAsync())!;
    }

    private static string FindMigrationsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "database", "migrations");
            if (File.Exists(Path.Combine(candidate, "006_operation_workflow_runtime.sql")))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate database/migrations.");
    }

    private sealed record WorkflowRow(
        string Status,
        string ContentHash,
        int Version,
        string WorkflowId,
        Guid? CreatedBy,
        DateTimeOffset? PublishedAt,
        string ContentJson);
}
