using System.Data.Common;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using Npgsql;

namespace LowCodePlatform.BusinessData.Infrastructure.Persistence;

/// <summary>
/// Internal handle backing an opaque <see cref="IBusinessTransaction"/>. Repositories obtain the
/// shared connection/transaction through this type so upper layers never see Npgsql types.
/// </summary>
internal sealed class NpgsqlBusinessTransaction : IBusinessTransaction
{
    public NpgsqlBusinessTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        Connection = connection ?? throw new ArgumentNullException(nameof(connection));
        Transaction = transaction ?? throw new ArgumentNullException(nameof(transaction));
    }

    public NpgsqlConnection Connection { get; }

    public NpgsqlTransaction Transaction { get; }

    DbConnection IBusinessDataTransactionScope.Connection => Connection;

    DbTransaction IBusinessDataTransactionScope.Transaction => Transaction;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// Acquires either the ambient transaction's connection or a fresh auto-commit connection.
/// </summary>
internal sealed class PostgresBusinessSession : IAsyncDisposable
{
    private readonly bool _ownsConnection;

    private PostgresBusinessSession(NpgsqlConnection connection, NpgsqlTransaction? transaction, bool ownsConnection)
    {
        Connection = connection;
        Transaction = transaction;
        _ownsConnection = ownsConnection;
    }

    public NpgsqlConnection Connection { get; }

    public NpgsqlTransaction? Transaction { get; }

    public static async Task<PostgresBusinessSession> OpenAsync(
        PostgresBusinessConnectionProvider provider,
        IBusinessDataTransactionScope? transaction,
        CancellationToken cancellationToken)
    {
        if (transaction is null)
        {
            var openedConnection = await provider.OpenAsync(cancellationToken).ConfigureAwait(false);
            return new PostgresBusinessSession(openedConnection, null, ownsConnection: true);
        }

        if (transaction.Connection is not NpgsqlConnection connection
            || transaction.Transaction is not NpgsqlTransaction scopedTransaction
            || !ReferenceEquals(scopedTransaction.Connection, connection))
        {
            throw new ArgumentException(
                "Transaction scope must expose one matching PostgreSQL connection and transaction.",
                nameof(transaction));
        }

        return new PostgresBusinessSession(connection, scopedTransaction, ownsConnection: false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_ownsConnection)
        {
            await Connection.DisposeAsync().ConfigureAwait(false);
        }
    }
}
