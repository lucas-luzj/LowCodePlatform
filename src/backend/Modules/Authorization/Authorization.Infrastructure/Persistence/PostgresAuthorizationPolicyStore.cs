using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Authorization.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL-backed <see cref="IAuthorizationPolicyStore"/> over <c>auth.access_policy</c>.
/// All SQL statements are parameterized; policy JSON documents are bound as JSONB parameters.
/// </summary>
public sealed class PostgresAuthorizationPolicyStore : IAuthorizationPolicyStore
{
    private const string ListActivePoliciesSql = """
        SELECT id,
               application_id,
               entity_code,
               role_code,
               effect,
               record_scope_json,
               field_policies_json,
               allow_aggregate,
               priority,
               is_active
        FROM auth.access_policy
        WHERE application_id = @application_id
          AND entity_code = @entity_code
          AND role_code = ANY(@role_codes)
          AND is_active = TRUE
        ORDER BY priority ASC, id ASC
        """;

    private const string UpsertPolicySql = """
        INSERT INTO auth.access_policy
            (id, application_id, entity_code, role_code, effect, record_scope_json,
             field_policies_json, allow_aggregate, priority, is_active)
        VALUES
            (@id, @application_id, @entity_code, @role_code, @effect, @record_scope_json,
             @field_policies_json, @allow_aggregate, @priority, @is_active)
        ON CONFLICT (application_id, entity_code, role_code) DO UPDATE SET
            effect = EXCLUDED.effect,
            record_scope_json = EXCLUDED.record_scope_json,
            field_policies_json = EXCLUDED.field_policies_json,
            allow_aggregate = EXCLUDED.allow_aggregate,
            priority = EXCLUDED.priority,
            is_active = EXCLUDED.is_active
        """;

    private const string GetPolicyRevisionSql = """
        SELECT revision
        FROM auth.resource_policy_revision
        WHERE application_id = @application_id
        """;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General);

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    public PostgresAuthorizationPolicyStore(PostgresConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
    }

    public PostgresAuthorizationPolicyStore(string connectionString)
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
    }

    public async Task<long> GetPolicyRevisionAsync(
        Guid applicationId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(GetPolicyRevisionSql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
        {
            Value = applicationId
        });

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull
            ? 0L
            : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<IReadOnlyList<EntityAccessPolicy>> ListPoliciesAsync(
        Guid applicationId,
        string entityCode,
        IReadOnlyCollection<string> roleCodes,
        CancellationToken cancellationToken = default)
    {
        if (roleCodes is null || roleCodes.Count == 0)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(entityCode))
        {
            return [];
        }

        var distinctRoles = roleCodes
            .Where(static code => !string.IsNullOrWhiteSpace(code))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (distinctRoles.Length == 0)
        {
            return [];
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(ListActivePoliciesSql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
        {
            Value = applicationId
        });
        command.Parameters.Add(new NpgsqlParameter("entity_code", NpgsqlDbType.Varchar)
        {
            Value = entityCode
        });
        command.Parameters.Add(new NpgsqlParameter("role_codes", NpgsqlDbType.Array | NpgsqlDbType.Varchar)
        {
            Value = distinctRoles
        });

        var policies = new List<EntityAccessPolicy>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var recordScopeJson = reader.GetString(5);
            var fieldPoliciesJson = reader.GetString(6);

            var recordScope = JsonSerializer.Deserialize<RecordScopeAst>(recordScopeJson, JsonOptions)
                ?? RecordScopeAst.None();
            var fieldPolicies = JsonSerializer.Deserialize<Dictionary<string, FieldPolicyRule>>(
                    fieldPoliciesJson,
                    JsonOptions)
                ?? new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal);
            FieldPolicyValidation.ValidateFieldPolicies(fieldPolicies);

            policies.Add(new EntityAccessPolicy(
                Id: reader.GetGuid(0),
                ApplicationId: reader.GetGuid(1),
                EntityCode: reader.GetString(2),
                RoleCode: reader.GetString(3),
                Effect: reader.GetString(4),
                RecordScope: recordScope,
                FieldPolicies: fieldPolicies,
                AllowAggregate: reader.GetBoolean(7),
                Priority: reader.GetInt32(8),
                IsActive: reader.GetBoolean(9)));
        }

        return policies;
    }

    public async Task SavePolicyAsync(
        EntityAccessPolicy policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        FieldPolicyValidation.ValidateFieldPolicies(policy.FieldPolicies);

        var recordScopeJson = JsonSerializer.Serialize(policy.RecordScope ?? RecordScopeAst.None(), JsonOptions);
        var fieldPoliciesJson = JsonSerializer.Serialize(
            policy.FieldPolicies ?? new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            JsonOptions);
        var policyId = policy.Id == Guid.Empty ? Guid.NewGuid() : policy.Id;

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(UpsertPolicySql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = policyId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = policy.ApplicationId });
        command.Parameters.Add(new NpgsqlParameter("entity_code", NpgsqlDbType.Varchar) { Value = policy.EntityCode });
        command.Parameters.Add(new NpgsqlParameter("role_code", NpgsqlDbType.Varchar) { Value = policy.RoleCode });
        command.Parameters.Add(new NpgsqlParameter("effect", NpgsqlDbType.Varchar) { Value = policy.Effect });
        command.Parameters.Add(new NpgsqlParameter("record_scope_json", NpgsqlDbType.Jsonb) { Value = recordScopeJson });
        command.Parameters.Add(new NpgsqlParameter("field_policies_json", NpgsqlDbType.Jsonb) { Value = fieldPoliciesJson });
        command.Parameters.Add(new NpgsqlParameter("allow_aggregate", NpgsqlDbType.Boolean) { Value = policy.AllowAggregate });
        command.Parameters.Add(new NpgsqlParameter("priority", NpgsqlDbType.Integer) { Value = policy.Priority });
        command.Parameters.Add(new NpgsqlParameter("is_active", NpgsqlDbType.Boolean) { Value = policy.IsActive });

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
