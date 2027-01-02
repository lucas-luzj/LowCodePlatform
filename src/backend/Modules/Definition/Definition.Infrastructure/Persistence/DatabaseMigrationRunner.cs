using LowCodePlatform.Infrastructure;
using Npgsql;

namespace LowCodePlatform.Definition.Infrastructure.Persistence;

/// <summary>
/// Executes the idempotent Definition base schema (001) and computed snapshot (020) migrations.
/// Used by integration tests and application startup initialization.
/// </summary>
public sealed class DatabaseMigrationRunner
{
    public const string MigrationFileName = "001_definition_schema.sql";
    public const string ComputedSnapshotMigrationFileName = "020_computed_definition_snapshot.sql";
    public const string RelativeMigrationPath = "database/migrations/" + MigrationFileName;

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;
    private readonly string _migrationFilePath;

    public DatabaseMigrationRunner(string connectionString, string? migrationFilePath = null)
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
        _migrationFilePath = ResolveMigrationFilePath(migrationFilePath);
    }

    public DatabaseMigrationRunner(PostgresConnectionFactory connectionFactory, string? migrationFilePath = null)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
        _migrationFilePath = ResolveMigrationFilePath(migrationFilePath);
    }

    public string MigrationFilePath => _migrationFilePath;

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        var sql = await File.ReadAllTextAsync(_migrationFilePath, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(sql))
        {
            throw new InvalidOperationException($"Migration file '{_migrationFilePath}' is empty.");
        }

        await ExecuteMigrationAsync(sql, cancellationToken).ConfigureAwait(false);

        var snapshotMigrationPath = Path.Combine(
            Path.GetDirectoryName(_migrationFilePath)!,
            ComputedSnapshotMigrationFileName);
        if (!File.Exists(snapshotMigrationPath))
        {
            throw new FileNotFoundException(
                $"Required computed snapshot migration file not found at '{snapshotMigrationPath}'.",
                snapshotMigrationPath);
        }

        var snapshotSql = await File.ReadAllTextAsync(snapshotMigrationPath, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(snapshotSql))
            throw new InvalidOperationException($"Migration file '{snapshotMigrationPath}' is empty.");
        await ExecuteMigrationAsync(snapshotSql, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteMigrationAsync(string sql, CancellationToken cancellationToken)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection, transaction)
        {
            CommandTimeout = 120
        };
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task MigrateAsync(
        string connectionString,
        string? migrationFilePath = null,
        CancellationToken cancellationToken = default)
    {
        var runner = new DatabaseMigrationRunner(connectionString, migrationFilePath);
        await runner.MigrateAsync(cancellationToken).ConfigureAwait(false);
    }

    public static string ResolveMigrationFilePath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var fullExplicit = Path.GetFullPath(explicitPath);
            if (!File.Exists(fullExplicit))
            {
                throw new FileNotFoundException(
                    $"Definition migration file not found at '{fullExplicit}'.",
                    fullExplicit);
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

        throw new FileNotFoundException(
            $"Could not locate '{RelativeMigrationPath}' by walking up from the application base directory or current directory.");
    }

    private static string? FindUpwards(string startDirectory)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "database", "migrations", MigrationFileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
