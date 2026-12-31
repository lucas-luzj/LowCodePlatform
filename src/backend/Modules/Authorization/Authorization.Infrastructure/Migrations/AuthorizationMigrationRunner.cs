using LowCodePlatform.Infrastructure;
using Npgsql;

namespace LowCodePlatform.Authorization.Infrastructure.Migrations;

/// <summary>
/// Executes the idempotent A-3 authorization schema migrations (004, 005, 011) in order.
/// Used by integration tests and application startup initialization. It never references
/// the Definition or BusinessData infrastructure modules.
/// </summary>
public sealed class AuthorizationMigrationRunner
{
    public static readonly IReadOnlyList<string> MigrationFileNames =
    [
        "004_authorization_schema.sql",
        "005_principal_department.sql",
        "011_a3_resource_authorization.sql"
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
        var scripts = new List<string>(MigrationFileNames.Count);
        foreach (var fileName in MigrationFileNames)
        {
            var path = Path.Combine(_migrationsDirectory, fileName);
            var sql = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(sql))
            {
                throw new InvalidOperationException($"Migration file '{path}' is empty.");
            }

            scripts.Add(sql);
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var sql in scripts)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction)
            {
                CommandTimeout = 120
            };
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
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
