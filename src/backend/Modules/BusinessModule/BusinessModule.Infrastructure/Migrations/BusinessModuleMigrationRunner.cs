using LowCodePlatform.Infrastructure;
using Npgsql;

namespace LowCodePlatform.BusinessModule.Infrastructure.Migrations;

/// <summary>Runs the additive BusinessModule draft, publication snapshot and activation migrations.</summary>
public sealed class BusinessModuleMigrationRunner
{
    public static readonly IReadOnlyList<string> MigrationFileNames =
    [
        "014_business_module_draft.sql",
        "017_business_module_publication_activation.sql"
    ];
    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;
    private readonly IReadOnlyList<string> _migrationPaths;

    public BusinessModuleMigrationRunner(string connectionString, string? migrationPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _openConnection = async cancellationToken =>
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        };
        _migrationPaths = ResolveMigrationPaths(migrationPath);
    }

    public BusinessModuleMigrationRunner(PostgresConnectionFactory factory, string? migrationPath = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _openConnection = factory.OpenConnectionAsync;
        _migrationPaths = ResolveMigrationPaths(migrationPath);
    }

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        foreach (var migrationPath in _migrationPaths)
        {
            var sql = await File.ReadAllTextAsync(migrationPath, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(sql))
                throw new InvalidOperationException($"Migration file '{migrationPath}' is empty.");

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 120 };
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static IReadOnlyList<string> ResolveMigrationPaths(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var path = Path.GetFullPath(explicitPath);
            if (!File.Exists(path)) throw new FileNotFoundException("BusinessModule migration was not found.", path);
            return [path];
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var migrationDirectory = Path.Combine(directory.FullName, "database", "migrations");
            var paths = MigrationFileNames
                .Select(fileName => Path.Combine(migrationDirectory, fileName))
                .ToArray();
            if (paths.All(File.Exists)) return paths;
            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate all BusinessModule database migrations.");
    }
}
