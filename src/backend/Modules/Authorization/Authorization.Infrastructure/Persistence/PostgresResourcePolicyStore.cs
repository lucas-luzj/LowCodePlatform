using System.Data;
using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Domain;
using LowCodePlatform.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Authorization.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL-backed <see cref="IResourcePolicyStore"/> over <c>auth.resource_policy</c> and
/// <c>auth.resource_policy_revision</c>. All SQL statements are strictly parameterized with exact
/// case-sensitive matching (no wildcards, no case folding), and every mutation executes atomically
/// with an application-row lock, optimistic revision check, monotonic revision bump, and
/// append-only <c>auth.audit_event</c> insert.
/// </summary>
public sealed class PostgresResourcePolicyStore : IResourcePolicyStore
{
    private const string AuditActionCreate = AuthorizationContractConstants.AuditEventResourcePolicyCreated;
    private const string AuditActionUpdate = AuthorizationContractConstants.AuditEventResourcePolicyUpdated;
    private const string AuditActionRevoke = AuthorizationContractConstants.AuditEventResourcePolicyRevoked;

    private const string SetTransactionReadOnlySql = "SET TRANSACTION READ ONLY";

    private const string SelectRevisionSql = """
        SELECT revision
        FROM auth.resource_policy_revision
        WHERE application_id = @application_id
        """;

    private const string SelectRevisionForUpdateSql = """
        SELECT revision
        FROM auth.resource_policy_revision
        WHERE application_id = @application_id
        FOR UPDATE
        """;

    private const string LockApplicationSql = """
        SELECT id
        FROM definition.application
        WHERE id = @application_id
        FOR UPDATE
        """;

    private const string ListActivePoliciesSql = """
        SELECT id, application_id, resource_type, resource_id, action, effect,
               subject_type, subject_id, department_scope, department_id, status,
               created_at, created_by, updated_at, updated_by
        FROM auth.resource_policy
        WHERE application_id = @application_id
          AND resource_type = @resource_type
          AND resource_id = @resource_id
          AND action = @action
          AND status = 'active'
          AND subject_type = 'role'
          AND subject_id = ANY(@role_codes)
        ORDER BY id ASC
        """;

    private const string GetByIdSql = """
        SELECT id, application_id, resource_type, resource_id, action, effect,
               subject_type, subject_id, department_scope, department_id, status,
               created_at, created_by, updated_at, updated_by
        FROM auth.resource_policy
        WHERE application_id = @application_id
          AND id = @id
        """;

    private const string InsertPolicySql = """
        INSERT INTO auth.resource_policy
            (id, application_id, resource_type, resource_id, action, effect,
             subject_type, subject_id, department_scope, department_id, status,
             created_at, created_by, updated_at, updated_by)
        VALUES
            (@id, @application_id, @resource_type, @resource_id, @action, @effect,
             @subject_type, @subject_id, @department_scope, @department_id, 'active',
             now(), @actor_id, now(), @actor_id)
        RETURNING id, application_id, resource_type, resource_id, action, effect,
                  subject_type, subject_id, department_scope, department_id, status,
                  created_at, created_by, updated_at, updated_by
        """;

    private const string UpdatePolicySql = """
        UPDATE auth.resource_policy
        SET effect = @effect,
            department_scope = @department_scope,
            department_id = @department_id,
            status = @status,
            updated_at = now(),
            updated_by = @actor_id
        WHERE application_id = @application_id
          AND id = @id
        RETURNING id, application_id, resource_type, resource_id, action, effect,
                  subject_type, subject_id, department_scope, department_id, status,
                  created_at, created_by, updated_at, updated_by
        """;

    private const string RevokePolicySql = """
        UPDATE auth.resource_policy
        SET status = 'revoked',
            updated_at = now(),
            updated_by = @actor_id
        WHERE application_id = @application_id
          AND id = @id
        RETURNING id, application_id, resource_type, resource_id, action, effect,
                  subject_type, subject_id, department_scope, department_id, status,
                  created_at, created_by, updated_at, updated_by
        """;

    private const string UpsertRevisionSql = """
        INSERT INTO auth.resource_policy_revision (application_id, revision, updated_at)
        VALUES (@application_id, @new_revision, now())
        ON CONFLICT (application_id) DO UPDATE
        SET revision = auth.resource_policy_revision.revision + 1,
            updated_at = now()
        RETURNING revision
        """;

    private const string InsertAuditEventSql = """
        INSERT INTO auth.audit_event
            (principal_id, active_department_id, action, resource_type, resource_id, result, correlation_id, details)
        VALUES
            (@principal_id, @active_department_id, @action, @resource_type, @resource_id, @result, @correlation_id, @details)
        """;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General);

    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;

    public PostgresResourcePolicyStore(PostgresConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
    }

    public PostgresResourcePolicyStore(string connectionString)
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
        return await ReadRevisionAsync(connection, transaction: null, SelectRevisionSql, applicationId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<(long Revision, IReadOnlyList<ResourcePolicy> Policies)> ListActivePoliciesAsync(
        Guid applicationId,
        string resourceType,
        string resourceId,
        string action,
        IReadOnlyCollection<string> roleCodes,
        CancellationToken cancellationToken = default)
    {
        var distinctRoles = roleCodes is null || roleCodes.Count == 0
            ? []
            : roleCodes
                .Where(static code => !string.IsNullOrWhiteSpace(code))
                .Distinct(StringComparer.Ordinal)
                .ToArray();

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection
            .BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken)
            .ConfigureAwait(false);
        await SetTransactionReadOnlyAsync(connection, transaction, cancellationToken).ConfigureAwait(false);

        var revision = await ReadRevisionAsync(
            connection,
            transaction,
            SelectRevisionSql,
            applicationId,
            cancellationToken).ConfigureAwait(false);

        if (distinctRoles.Length == 0
            || string.IsNullOrEmpty(resourceType)
            || string.IsNullOrEmpty(resourceId)
            || string.IsNullOrEmpty(action))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (revision, []);
        }

        var policies = new List<ResourcePolicy>();
        await using (var command = new NpgsqlCommand(ListActivePoliciesSql, connection, transaction))
        {
            command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
            {
                Value = applicationId
            });
            command.Parameters.Add(new NpgsqlParameter("resource_type", NpgsqlDbType.Varchar)
            {
                Value = resourceType
            });
            command.Parameters.Add(new NpgsqlParameter("resource_id", NpgsqlDbType.Varchar)
            {
                Value = resourceId
            });
            command.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Varchar)
            {
                Value = action
            });
            command.Parameters.Add(new NpgsqlParameter("role_codes", NpgsqlDbType.Array | NpgsqlDbType.Varchar)
            {
                Value = distinctRoles
            });

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                policies.Add(ReadPolicy(reader));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return (revision, policies);
    }

    public async Task<ResourcePolicyListResult> ListPoliciesByApplicationAsync(
        Guid applicationId,
        string? resourceType = null,
        string? resourceId = null,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        var filters = new List<string> { "application_id = @application_id" };
        if (resourceType is not null)
        {
            filters.Add("resource_type = @resource_type");
        }

        if (resourceId is not null)
        {
            filters.Add("resource_id = @resource_id");
        }

        if (status is not null)
        {
            filters.Add("status = @status");
        }

        var sql = $"""
            SELECT id, application_id, resource_type, resource_id, action, effect,
                   subject_type, subject_id, department_scope, department_id, status,
                   created_at, created_by, updated_at, updated_by
            FROM auth.resource_policy
            WHERE {string.Join(" AND ", filters)}
            ORDER BY resource_type, resource_id, action, effect, subject_id, id
            """;

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection
            .BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken)
            .ConfigureAwait(false);
        await SetTransactionReadOnlyAsync(connection, transaction, cancellationToken).ConfigureAwait(false);

        var revision = await ReadRevisionAsync(
            connection,
            transaction,
            SelectRevisionSql,
            applicationId,
            cancellationToken).ConfigureAwait(false);

        var policies = new List<ResourcePolicy>();
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        {
            command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
            {
                Value = applicationId
            });
            if (resourceType is not null)
            {
                command.Parameters.Add(new NpgsqlParameter("resource_type", NpgsqlDbType.Varchar)
                {
                    Value = resourceType
                });
            }

            if (resourceId is not null)
            {
                command.Parameters.Add(new NpgsqlParameter("resource_id", NpgsqlDbType.Varchar)
                {
                    Value = resourceId
                });
            }

            if (status is not null)
            {
                command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar)
                {
                    Value = status
                });
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                policies.Add(ReadPolicy(reader));
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ResourcePolicyListResult(applicationId, revision, policies);
    }

    public async Task<ResourcePolicy?> GetByIdAsync(
        Guid applicationId,
        Guid policyId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(GetByIdSql, connection);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
        {
            Value = applicationId
        });
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid)
        {
            Value = policyId
        });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadPolicy(reader)
            : null;
    }

    public Task<ResourcePolicyMutationResult> CreatePolicyAsync(
        CreateResourcePolicyCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!ResourceAuthorizationRegistry.ValidatePolicyFields(
                command.ApplicationId,
                command.ResourceType,
                command.ResourceId,
                command.Action,
                command.Effect,
                command.SubjectType,
                command.SubjectId,
                command.DepartmentScope,
                command.DepartmentId,
                AuthorizationContractConstants.PolicyStatusActive,
                out var errorMessage))
        {
            throw AuthorizationException.PolicyInvalid(errorMessage ?? "Invalid resource policy.");
        }

        return ExecuteMutationAsync(
            command.ApplicationId,
            command.ExpectedRevision,
            command.ActorId,
            command.CorrelationId,
            AuditActionCreate,
            async (connection, transaction, ct) =>
            {
                await using var sqlCommand = new NpgsqlCommand(InsertPolicySql, connection, transaction);
                sqlCommand.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid)
                {
                    Value = Guid.NewGuid()
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
                {
                    Value = command.ApplicationId
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("resource_type", NpgsqlDbType.Varchar)
                {
                    Value = command.ResourceType
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("resource_id", NpgsqlDbType.Varchar)
                {
                    Value = command.ResourceId
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Varchar)
                {
                    Value = command.Action
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("effect", NpgsqlDbType.Varchar)
                {
                    Value = command.Effect
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("subject_type", NpgsqlDbType.Varchar)
                {
                    Value = command.SubjectType
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("subject_id", NpgsqlDbType.Varchar)
                {
                    Value = command.SubjectId
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("department_scope", NpgsqlDbType.Varchar)
                {
                    Value = command.DepartmentScope
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("department_id", NpgsqlDbType.Uuid)
                {
                    Value = command.DepartmentId is { } departmentId ? departmentId : DBNull.Value
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("actor_id", NpgsqlDbType.Uuid)
                {
                    Value = command.ActorId is { } actorId ? actorId : DBNull.Value
                });

                await using var reader = await sqlCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    throw new InvalidOperationException("Insert into auth.resource_policy did not return a row.");
                }

                return ReadPolicy(reader);
            },
            cancellationToken);
    }

    public Task<ResourcePolicyMutationResult> UpdatePolicyAsync(
        UpdateResourcePolicyCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.ApplicationId == Guid.Empty)
        {
            throw AuthorizationException.PolicyInvalid("Policy ApplicationId must not be empty.");
        }

        if (!string.Equals(command.Effect, AuthorizationContractConstants.EffectPermit, StringComparison.Ordinal)
            && !string.Equals(command.Effect, AuthorizationContractConstants.EffectDeny, StringComparison.Ordinal))
        {
            throw AuthorizationException.PolicyInvalid($"Invalid policy effect '{command.Effect}'.");
        }

        if (!ResourceAuthorizationRegistry.ValidateDepartmentScope(
                command.DepartmentScope,
                command.DepartmentId,
                out var scopeError))
        {
            throw AuthorizationException.PolicyInvalid(scopeError ?? "Invalid department scope.");
        }

        if (!string.Equals(command.Status, AuthorizationContractConstants.PolicyStatusActive, StringComparison.Ordinal)
            && !string.Equals(command.Status, AuthorizationContractConstants.PolicyStatusRevoked, StringComparison.Ordinal))
        {
            throw AuthorizationException.PolicyInvalid($"Invalid policy status '{command.Status}'.");
        }

        return ExecuteMutationAsync(
            command.ApplicationId,
            command.ExpectedRevision,
            command.ActorId,
            command.CorrelationId,
            AuditActionUpdate,
            async (connection, transaction, ct) =>
            {
                await using var sqlCommand = new NpgsqlCommand(UpdatePolicySql, connection, transaction);
                sqlCommand.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
                {
                    Value = command.ApplicationId
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid)
                {
                    Value = command.PolicyId
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("effect", NpgsqlDbType.Varchar)
                {
                    Value = command.Effect
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("department_scope", NpgsqlDbType.Varchar)
                {
                    Value = command.DepartmentScope
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("department_id", NpgsqlDbType.Uuid)
                {
                    Value = command.DepartmentId is { } departmentId ? departmentId : DBNull.Value
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar)
                {
                    Value = command.Status
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("actor_id", NpgsqlDbType.Uuid)
                {
                    Value = command.ActorId is { } actorId ? actorId : DBNull.Value
                });

                await using var reader = await sqlCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    throw AuthorizationException.PolicyNotFound(
                        $"Resource policy '{command.PolicyId:D}' was not found in application '{command.ApplicationId:D}'.");
                }

                return ReadPolicy(reader);
            },
            cancellationToken);
    }

    public Task<ResourcePolicyMutationResult> RevokePolicyAsync(
        RevokeResourcePolicyCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        return ExecuteMutationAsync(
            command.ApplicationId,
            command.ExpectedRevision,
            command.ActorId,
            command.CorrelationId,
            AuditActionRevoke,
            async (connection, transaction, ct) =>
            {
                await using var sqlCommand = new NpgsqlCommand(RevokePolicySql, connection, transaction);
                sqlCommand.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
                {
                    Value = command.ApplicationId
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid)
                {
                    Value = command.PolicyId
                });
                sqlCommand.Parameters.Add(new NpgsqlParameter("actor_id", NpgsqlDbType.Uuid)
                {
                    Value = command.ActorId is { } actorId ? actorId : DBNull.Value
                });

                await using var reader = await sqlCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
                if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    throw AuthorizationException.PolicyNotFound(
                        $"Resource policy '{command.PolicyId:D}' was not found in application '{command.ApplicationId:D}'.");
                }

                return ReadPolicy(reader);
            },
            cancellationToken);
    }

    private async Task<ResourcePolicyMutationResult> ExecuteMutationAsync(
        Guid applicationId,
        long expectedRevision,
        Guid? actorId,
        string correlationId,
        string auditAction,
        Func<NpgsqlConnection, NpgsqlTransaction, CancellationToken, Task<ResourcePolicy>> mutateAsync,
        CancellationToken cancellationToken)
    {
        if (expectedRevision < 0)
        {
            throw AuthorizationException.PolicyInvalid("ExpectedRevision must be non-negative.");
        }

        await using var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await LockApplicationOrThrowAsync(connection, transaction, applicationId, cancellationToken)
                .ConfigureAwait(false);

            var currentRevision = await ReadRevisionAsync(
                connection,
                transaction,
                SelectRevisionForUpdateSql,
                applicationId,
                cancellationToken).ConfigureAwait(false);

            if (expectedRevision != currentRevision)
            {
                throw AuthorizationException.PolicyConflict(
                    $"Policy revision conflict for application '{applicationId:D}'. Expected {expectedRevision}, current is {currentRevision}.");
            }

            var policy = await mutateAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            var newRevision = await IncrementRevisionAsync(connection, transaction, applicationId, cancellationToken)
                .ConfigureAwait(false);

            await InsertAuditEventAsync(
                connection,
                transaction,
                actorId,
                auditAction,
                correlationId,
                policy,
                newRevision,
                cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new ResourcePolicyMutationResult(policy, newRevision);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await SafeRollbackAsync(transaction, cancellationToken).ConfigureAwait(false);
            throw AuthorizationException.PolicyConflict(
                $"A resource policy with the same key already exists in application '{applicationId:D}'.");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.CheckViolation)
        {
            await SafeRollbackAsync(transaction, cancellationToken).ConfigureAwait(false);
            throw AuthorizationException.PolicyInvalid(
                $"Resource policy violated constraint '{ex.ConstraintName}'.");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            await SafeRollbackAsync(transaction, cancellationToken).ConfigureAwait(false);
            throw AuthorizationException.PolicyInvalid(
                "Referenced application or department does not exist.");
        }
        catch
        {
            await SafeRollbackAsync(transaction, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task SetTransactionReadOnlyAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(SetTransactionReadOnlySql, connection, transaction);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task LockApplicationOrThrowAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid applicationId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(LockApplicationSql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
        {
            Value = applicationId
        });

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (result is null || result == DBNull.Value)
        {
            throw AuthorizationException.ResourceMismatch(
                $"Application '{applicationId:D}' was not found.");
        }
    }

    private static async Task<long> ReadRevisionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string sql,
        Guid applicationId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
        {
            Value = applicationId
        });

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is null || result == DBNull.Value ? 0L : Convert.ToInt64(result);
    }

    private static async Task<long> IncrementRevisionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid applicationId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(UpsertRevisionSql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid)
        {
            Value = applicationId
        });
        command.Parameters.Add(new NpgsqlParameter("new_revision", NpgsqlDbType.Bigint)
        {
            Value = 1L
        });

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(result);
    }

    private static async Task InsertAuditEventAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid? actorId,
        string auditAction,
        string correlationId,
        ResourcePolicy policy,
        long revision,
        CancellationToken cancellationToken)
    {
        var detailsJson = JsonSerializer.Serialize(new
        {
            policy_id = policy.Id,
            application_id = policy.ApplicationId,
            policy_action = policy.Action,
            effect = policy.Effect,
            subject_type = policy.SubjectType,
            subject_id = policy.SubjectId,
            department_scope = policy.DepartmentScope,
            department_id = policy.DepartmentId,
            status = policy.Status,
            revision
        }, JsonOptions);

        await using var command = new NpgsqlCommand(InsertAuditEventSql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid)
        {
            Value = actorId is { } id ? id : DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("active_department_id", NpgsqlDbType.Uuid)
        {
            Value = DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Varchar)
        {
            Value = auditAction
        });
        command.Parameters.Add(new NpgsqlParameter("resource_type", NpgsqlDbType.Varchar)
        {
            Value = policy.ResourceType
        });
        command.Parameters.Add(new NpgsqlParameter("resource_id", NpgsqlDbType.Text)
        {
            Value = policy.ResourceId
        });
        command.Parameters.Add(new NpgsqlParameter("result", NpgsqlDbType.Varchar)
        {
            Value = "ok"
        });
        command.Parameters.Add(new NpgsqlParameter("correlation_id", NpgsqlDbType.Varchar)
        {
            Value = (object?)correlationId ?? DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("details", NpgsqlDbType.Jsonb)
        {
            Value = detailsJson
        });

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task SafeRollbackAsync(NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        try
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Ignore rollback failures so the original exception propagates.
        }
    }

    private static ResourcePolicy ReadPolicy(NpgsqlDataReader reader) =>
        new(
            Id: reader.GetGuid(0),
            ApplicationId: reader.GetGuid(1),
            ResourceType: reader.GetString(2),
            ResourceId: reader.GetString(3),
            Action: reader.GetString(4),
            Effect: reader.GetString(5),
            SubjectType: reader.GetString(6),
            SubjectId: reader.GetString(7),
            DepartmentScope: reader.GetString(8),
            DepartmentId: reader.IsDBNull(9) ? null : reader.GetGuid(9),
            Status: reader.GetString(10),
            CreatedAt: ReadTimestamp(reader, 11),
            CreatedBy: reader.IsDBNull(12) ? null : reader.GetGuid(12),
            UpdatedAt: ReadTimestamp(reader, 13),
            UpdatedBy: reader.IsDBNull(14) ? null : reader.GetGuid(14));

    private static DateTimeOffset ReadTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.GetValue(ordinal) switch
        {
            DateTimeOffset offset => offset,
            DateTime dateTime => new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)),
            var other => throw new InvalidOperationException(
                $"Unexpected resource policy timestamp type '{other.GetType().Name}'.")
        };
}
