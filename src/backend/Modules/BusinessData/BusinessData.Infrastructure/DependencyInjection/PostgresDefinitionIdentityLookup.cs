using LowCodePlatform.BusinessData.Application.Services;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.BusinessData.Infrastructure.DependencyInjection;

/// <summary>
/// Resolves the stable <c>definition.definition.id</c> master row for an application-scoped
/// definition code. Used by <see cref="RecordIdentityResolver"/> so that A-2 foreign keys
/// (<c>business_record.entity_id</c>, <c>storage_mapping.entity_id</c>,
/// <c>record_relation.relationship_id</c>) reference the definition master row rather than a
/// version row. All SQL is parameterized.
/// </summary>
public sealed class PostgresDefinitionIdentityLookup : IDefinitionIdentityLookup
{
    private readonly PostgresConnectionFactory _connectionFactory;

    public PostgresDefinitionIdentityLookup(PostgresConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    public async Task<Guid?> GetDefinitionMasterIdAsync(
        string applicationCode,
        string definitionType,
        string definitionCode,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionType);
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionCode);

        const string sql = """
            SELECT d.id
            FROM definition.definition d
            JOIN definition.application a ON a.id = d.application_id
            WHERE a.application_code = @application_code
              AND d.definition_type = @definition_type
              AND d.definition_code = @definition_code
            LIMIT 1
            """;

        await using var connection = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_code", NpgsqlDbType.Varchar) { Value = applicationCode });
        command.Parameters.Add(new NpgsqlParameter("definition_type", NpgsqlDbType.Varchar) { Value = definitionType });
        command.Parameters.Add(new NpgsqlParameter("definition_code", NpgsqlDbType.Varchar) { Value = definitionCode });
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is Guid id ? id : null;
    }
}
