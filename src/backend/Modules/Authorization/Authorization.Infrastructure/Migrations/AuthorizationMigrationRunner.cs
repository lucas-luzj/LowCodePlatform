using LowCodePlatform.Infrastructure;
using Npgsql;

namespace LowCodePlatform.Authorization.Infrastructure.Migrations;

/// <summary>
/// Executes the idempotent A-3 authorization schema migrations (004, 005, 011, 012, 013, 016) in order.
/// Used by integration tests and application startup initialization. It never references
/// the Definition or BusinessData infrastructure modules.
/// </summary>
public sealed class AuthorizationMigrationRunner
{
    public static readonly IReadOnlyList<string> MigrationFileNames =
    [
        "004_authorization_schema.sql",
        "005_principal_department.sql",
        "011_a3_resource_authorization.sql",
        "012_auth_principal_department_trigger_no_reactivate.sql",
        "013_auth_access_policy_revision_trigger.sql",
        "016_a3_business_module_resource_authorization.sql"
    ];

    private const string ProbeFile = "004_authorization_schema.sql";

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;
    private readonly string _migrationsDirectory;

    public AuthorizationMigrationRunner(string connectionString, string? migrationsDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Connection string must not be empty.", nameof(connectionString));
        }

        _openConnection = async cancellationToken =>
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        };
        _migrationsDirectory = ResolveMigrationsDirectory(migrationsDirectory);
    }

    public AuthorizationMigrationRunner(PostgresConnectionFactory connectionFactory, string? migrationsDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
        _migrationsDirectory = ResolveMigrationsDirectory(migrationsDirectory);
    }

    public string MigrationsDirectory => _migrationsDirectory;

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        var scripts = new List<(string FileName, string Sql)>(MigrationFileNames.Count);
        foreach (var fileName in MigrationFileNames)
        {
            var path = Path.Combine(_migrationsDirectory, fileName);
            var sql = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(sql))
            {
                throw new InvalidOperationException($"Migration file '{path}' is empty.");
            }

            scripts.Add((fileName, sql));
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Serialize startup migrations across API instances so version checks and application
        // happen exactly once even when several nodes start concurrently.
        await using (var lockCommand = new NpgsqlCommand(
                         "SELECT pg_advisory_xact_lock(1280067148, 12)",
                         connection,
                         transaction))
        {
            await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var historyCommand = new NpgsqlCommand(
                         """
                         CREATE SCHEMA IF NOT EXISTS auth;
                         CREATE TABLE IF NOT EXISTS auth.schema_migration_history (
                             migration_id VARCHAR(200) PRIMARY KEY,
                             applied_at TIMESTAMPTZ NOT NULL DEFAULT now()
                         );
                         """,
                         connection,
                         transaction))
        {
            await historyCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Adopt databases that were initialized by the previous runner, which replayed all
        // scripts on every startup and did not persist a migration ledger. Existing objects are
        // authoritative evidence that those one-time scripts have already run. In particular,
        // never replay 005 against an existing principal_department table: its legacy backfill
        // could recreate memberships deliberately removed after the original migration.
        await BaselineExistingMigrationsAsync(connection, transaction, cancellationToken).ConfigureAwait(false);

        foreach (var (fileName, sql) in scripts)
        {
            if (await IsMigrationAppliedAsync(connection, transaction, fileName, cancellationToken)
                    .ConfigureAwait(false))
            {
                continue;
            }

            await using (var command = new NpgsqlCommand(sql, connection, transaction)
            {
                CommandTimeout = 120
            })
            {
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await MarkMigrationAppliedAsync(connection, transaction, fileName, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task BaselineExistingMigrationsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        var legacyArtifacts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["004_authorization_schema.sql"] = "auth.principal",
            ["005_principal_department.sql"] = "auth.principal_department",
            ["011_a3_resource_authorization.sql"] = "auth.resource_policy"
        };

        foreach (var (migrationId, relationName) in legacyArtifacts)
        {
            if (await IsMigrationAppliedAsync(connection, transaction, migrationId, cancellationToken)
                    .ConfigureAwait(false))
            {
                continue;
            }

            await using var probe = new NpgsqlCommand(
                "SELECT to_regclass(@relation_name) IS NOT NULL",
                connection,
                transaction);
            probe.Parameters.AddWithValue("relation_name", relationName);
            var exists = (bool)(await probe.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
            if (exists)
            {
                await MarkMigrationAppliedAsync(connection, transaction, migrationId, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private static async Task<bool> IsMigrationAppliedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string migrationId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM auth.schema_migration_history WHERE migration_id = @migration_id)",
            connection,
            transaction);
        command.Parameters.AddWithValue("migration_id", migrationId);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? false);
    }

    private static async Task MarkMigrationAppliedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string migrationId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.schema_migration_history (migration_id)
            VALUES (@migration_id)
            ON CONFLICT (migration_id) DO NOTHING
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("migration_id", migrationId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task MigrateAsync(
        string connectionString,
        string? migrationsDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var runner = new AuthorizationMigrationRunner(connectionString, migrationsDirectory);
        await runner.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }

    public static string ResolveMigrationsDirectory(string? explicitDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            var fullExplicit = Path.GetFullPath(explicitDirectory);
            if (!File.Exists(Path.Combine(fullExplicit, ProbeFile)))
            {
                throw new DirectoryNotFoundException(
                    $"Authorization migrations directory '{fullExplicit}' does not contain '{ProbeFile}'.");
            }

            return fullExplicit;
        }

        var roots = new[]
        {
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory()
        };

        foreach (var root in roots)
        {
            var candidate = FindUpwards(root);
            if (candidate is not null)
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException(
            $"Could not locate 'database/migrations/{ProbeFile}' by walking up from the application base directory or current directory.");
    }

    private static string? FindUpwards(string startDirectory)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "database", "migrations");
            if (File.Exists(Path.Combine(candidate, ProbeFile)))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
