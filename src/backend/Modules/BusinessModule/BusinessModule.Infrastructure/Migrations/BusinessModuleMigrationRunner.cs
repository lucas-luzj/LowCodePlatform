using LowCodePlatform.Infrastructure;
using Npgsql;

namespace LowCodePlatform.BusinessModule.Infrastructure.Migrations;

/// <summary>Runs only the additive BusinessModule persistence migration.</summary>
public sealed class BusinessModuleMigrationRunner
{
    public const string MigrationFileName = "014_business_module_draft.sql";
    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;
    private readonly string _migrationPath;

    public BusinessModuleMigrationRunner(string connectionString, string? migrationPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _openConnection = async cancellationToken =>
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        };
        _migrationPath = ResolveMigrationPath(migrationPath);
    }

    public BusinessModuleMigrationRunner(PostgresConnectionFactory factory, string? migrationPath = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _openConnection = factory.OpenConnectionAsync;
        _migrationPath = ResolveMigrationPath(migrationPath);
    }

    public async Task MigrateAsync(CancellationToken cancellationToken = default)
    {
        var sql = await File.ReadAllTextAsync(_migrationPath, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(sql))
            throw new InvalidOperationException($"Migration file '{_migrationPath}' is empty.");

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string ResolveMigrationPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var path = Path.GetFullPath(explicitPath);
            if (!File.Exists(path)) throw new FileNotFoundException("BusinessModule migration was not found.", path);
            return path;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var path = Path.Combine(directory.FullName, "database", "migrations", MigrationFileName);
            if (File.Exists(path)) return path;
            directory = directory.Parent;
        }

        throw new FileNotFoundException($"Could not locate database/migrations/{MigrationFileName}.");
    }
}
