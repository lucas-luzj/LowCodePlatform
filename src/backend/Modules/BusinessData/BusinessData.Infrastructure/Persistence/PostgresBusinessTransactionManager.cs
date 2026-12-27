using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Infrastructure;
using Npgsql;

namespace LowCodePlatform.BusinessData.Infrastructure.Persistence;

/// <summary>
/// Runs an operation inside a single PostgreSQL transaction. Any exception rolls the transaction
/// back and is rethrown unchanged; a rollback failure surfaces as
/// <see cref="BusinessDataErrorCodes.TransactionRollbackFailed"/>.
/// </summary>
public sealed class PostgresBusinessTransactionManager : IBusinessTransactionManager
{
    private readonly PostgresBusinessConnectionProvider _connections;

    public PostgresBusinessTransactionManager(PostgresConnectionFactory connectionFactory)
    {
        _connections = new PostgresBusinessConnectionProvider(connectionFactory);
    }

    public PostgresBusinessTransactionManager(string connectionString)
    {
        _connections = new PostgresBusinessConnectionProvider(connectionString);
    }

    public async Task<T> ExecuteAsync<T>(
        Func<IBusinessTransaction, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var scope = new NpgsqlBusinessTransaction(connection, transaction);

        try
        {
            var result = await operation(scope, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (Exception operationException)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception rollbackException)
            {
                throw new BusinessDataException(
                    BusinessDataErrorCodes.TransactionRollbackFailed,
                    $"Transaction rollback failed after error: {operationException.Message}",
                    httpStatusCode: 500,
                    diagnostics: null,
                    innerException: rollbackException);
            }

            throw;
        }
    }
}
