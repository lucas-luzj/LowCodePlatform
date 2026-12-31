using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace LowCodePlatform.IntegrationTestSupport;

/// <summary>
/// Class-scoped shared PostgreSQL databases for integration tests.
/// <para>
/// Each test class (identified by <c>GetType()</c>) gets exactly one temporary database that is
/// created and migrated on first use. Every subsequent test of the same class reuses it and
/// resets its data with <c>TRUNCATE ... RESTART IDENTITY CASCADE</c> before running, which keeps
/// test isolation while avoiding a fresh CREATE DATABASE + full migration replay per test.
/// Different test classes never share a database, so xUnit class-level parallelism is preserved.
/// All databases created through this registry are dropped (best effort) when the test host
/// process exits.
/// </para>
/// </summary>
public static class SharedDatabaseRegistry
{
    private sealed record Entry(string DatabaseName, string AdminConnectionString, string ConnectionString);

    private static readonly ConcurrentDictionary<Type, Lazy<Task<Entry>>> Entries = new();
    private static readonly ConcurrentBag<Entry> CreatedEntries = new();
    private static int _cleanupRegistered;

    /// <summary>
    /// Returns the connection string of the class-scoped database for <paramref name="owner"/>.
    /// On first acquisition the database is created and <paramref name="initializeNewDatabaseAsync"/>
    /// (create + migrations) is invoked once; on every acquisition the data is reset.
    /// </summary>
    public static async Task<string> AcquireAsync(
        Type owner,
        string databaseNamePrefix,
        string adminConnectionString,
        Func<string, string, Task> initializeNewDatabaseAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseNamePrefix);
        ArgumentException.ThrowIfNullOrWhiteSpace(adminConnectionString);
        ArgumentNullException.ThrowIfNull(initializeNewDatabaseAsync);

        var lazy = Entries.GetOrAdd(
            owner,
            _ => new Lazy<Task<Entry>>(
                () => CreateEntryAsync(owner, databaseNamePrefix, adminConnectionString, initializeNewDatabaseAsync),
                LazyThreadSafetyMode.ExecutionAndPublication));

        Entry entry;
        try
        {
            entry = await lazy.Value.ConfigureAwait(false);
        }
        catch
        {
            Entries.TryRemove(owner, out _);
            throw;
        }

        await TruncateAllUserTablesAsync(entry.ConnectionString, cancellationToken).ConfigureAwait(false);
        return entry.ConnectionString;
    }

    /// <summary>
    /// Deletes all rows from every base table in every non-system schema. Schema objects
    /// (tables, triggers, functions, constraints) created by migrations are preserved.
    /// </summary>
    public static async Task TruncateAllUserTablesAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var tables = new List<string>();
        await using (var listCommand = new NpgsqlCommand(
                         """
                         SELECT table_schema, table_name
                         FROM information_schema.tables
                         WHERE table_type = 'BASE TABLE'
                           AND table_schema NOT IN ('pg_catalog', 'information_schema')
                         ORDER BY table_schema, table_name
                         """,
                         connection))
        await using (var reader = await listCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                tables.Add($"\"{reader.GetString(0)}\".\"{reader.GetString(1)}\"");
            }
        }

        if (tables.Count == 0)
        {
            return;
        }

        await using var truncateCommand = new NpgsqlCommand(
            "TRUNCATE TABLE " + string.Join(", ", tables) + " RESTART IDENTITY CASCADE",
            connection)
        {
            CommandTimeout = 60
        };
        await truncateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Best-effort synchronous cleanup used by the process-exit hook.</summary>
    public static void DropAll()
    {
        foreach (var entry in CreatedEntries)
        {
            try
            {
                NpgsqlConnection.ClearAllPools();
                using var connection = new NpgsqlConnection(entry.AdminConnectionString);
                connection.Open();
                using var command = new NpgsqlCommand(
                    $"DROP DATABASE IF EXISTS \"{entry.DatabaseName}\" WITH (FORCE)",
                    connection)
                {
                    CommandTimeout = 30
                };
                command.ExecuteNonQuery();
            }
            catch
            {
                // Best-effort cleanup; never throw from process exit.
            }
        }
    }

    private static async Task<Entry> CreateEntryAsync(
        Type owner,
        string databaseNamePrefix,
        string adminConnectionString,
        Func<string, string, Task> initializeNewDatabaseAsync)
    {
        var ownerPrefix = databaseNamePrefix + "_" + Sanitize(owner.Name) + "_" + OwnerHash(owner) + "_";
        var databaseName = ownerPrefix + Guid.NewGuid().ToString("N")[..8];

        var adminBuilder = new NpgsqlConnectionStringBuilder(adminConnectionString) { Pooling = false };
        if (string.IsNullOrWhiteSpace(adminBuilder.Database))
        {
            adminBuilder.Database = "postgres";
        }

        var admin = adminBuilder.ConnectionString;

        // Drop databases left behind by an earlier run of the same test class (e.g. a test host
        // that was killed before its process-exit hook ran). Only databases for this exact owner
        // are touched, so parallel classes/runs are never affected.
        await DropStaleOwnerDatabasesAsync(admin, ownerPrefix).ConfigureAwait(false);

        await using (var connection = new NpgsqlConnection(admin))
        {
            await connection.OpenAsync().ConfigureAwait(false);
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", connection);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        // Pooling stays enabled for the shared class database: it is never dropped between tests
        // (only at process exit, after ClearAllPools), so per-request/per-helper connections reuse
        // sockets instead of paying a TCP + auth handshake on every call.
        var builder = new NpgsqlConnectionStringBuilder(adminConnectionString)
        {
            Database = databaseName,
            Pooling = true,
            MaxPoolSize = 50
        };
        var connectionString = builder.ConnectionString;

        await initializeNewDatabaseAsync(databaseName, connectionString).ConfigureAwait(false);

        var entry = new Entry(databaseName, admin, connectionString);
        CreatedEntries.Add(entry);
        EnsureCleanupRegistered();
        return entry;
    }

    private static void EnsureCleanupRegistered()
    {
        if (Interlocked.Exchange(ref _cleanupRegistered, 1) == 0)
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => DropAll();
        }
    }

    private static async Task DropStaleOwnerDatabasesAsync(string adminConnectionString, string ownerPrefix)
    {
        try
        {
            await using var connection = new NpgsqlConnection(adminConnectionString);
            await connection.OpenAsync().ConfigureAwait(false);

            var stale = new List<string>();
            await using (var listCommand = new NpgsqlCommand(
                             "SELECT datname FROM pg_database WHERE starts_with(datname, @prefix)",
                             connection))
            {
                listCommand.Parameters.AddWithValue("prefix", ownerPrefix);
                await using var reader = await listCommand.ExecuteReaderAsync().ConfigureAwait(false);
                while (await reader.ReadAsync().ConfigureAwait(false))
                {
                    stale.Add(reader.GetString(0));
                }
            }

            foreach (var databaseName in stale)
            {
                try
                {
                    await using var dropCommand = new NpgsqlCommand(
                        $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)",
                        connection)
                    {
                        CommandTimeout = 30
                    };
                    await dropCommand.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
                catch (PostgresException)
                {
                    // Best-effort cleanup of stale databases.
                }
            }
        }
        catch (PostgresException)
        {
            // Best-effort cleanup; never block test startup on stale database cleanup.
        }
    }

    private static string OwnerHash(Type owner)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(owner.FullName ?? owner.Name));
        return Convert.ToHexString(bytes, 0, 4).ToLowerInvariant();
    }

    private static string Sanitize(string name)
    {
        var chars = name.Where(char.IsLetterOrDigit).Take(24).ToArray();
        return chars.Length == 0 ? "tests" : new string(chars);
    }
}
