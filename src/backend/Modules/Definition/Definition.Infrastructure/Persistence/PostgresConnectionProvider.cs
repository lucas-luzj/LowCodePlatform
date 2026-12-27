using LowCodePlatform.Infrastructure;
using Npgsql;

namespace LowCodePlatform.Definition.Infrastructure.Persistence;

internal sealed class PostgresConnectionProvider
{
    private readonly PostgresConnectionFactory? _factory;
    private readonly string _connectionString;

    public PostgresConnectionProvider(PostgresConnectionFactory factory)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _connectionString = string.Empty;
    }

    public PostgresConnectionProvider(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Connection string must not be empty.", nameof(connectionString));
        }

        _connectionString = connectionString;
    }

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        if (_factory is not null)
        {
            return await _factory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }

        var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }
}
