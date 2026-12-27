using Microsoft.Extensions.Configuration;
using Npgsql;

namespace LowCodePlatform.Infrastructure;

public sealed class PostgresConnectionFactory
{
    private readonly string _connectionString;

    public PostgresConnectionFactory(IConfiguration configuration)
    {
        var envVarName = configuration["Database:ConnectionStringEnvVar"] ?? "PG_CONNECTION_STRING";
        var fromEnv = Environment.GetEnvironmentVariable(envVarName);
        var fromConfig = configuration.GetConnectionString("PostgreSQL");

        _connectionString = !string.IsNullOrWhiteSpace(fromEnv)
            ? fromEnv
            : fromConfig ?? string.Empty;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_connectionString);

    public NpgsqlDataSource CreateDataSource()
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException(
                "PostgreSQL connection string is not configured. Set the PG_CONNECTION_STRING environment variable.");
        }

        return NpgsqlDataSource.Create(_connectionString);
    }

    public async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException(
                "PostgreSQL connection string is not configured. Set the PG_CONNECTION_STRING environment variable.");
        }

        var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }
}
