using System.Text.Json;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Workflow.Application.Abstractions;
using LowCodePlatform.Workflow.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Workflow.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL implementation of <see cref="IWorkflowStore"/> over <c>workflow.instance</c>,
/// <c>workflow.human_task</c>, <c>workflow.wait_state</c> and <c>workflow.event_inbox</c>.
/// Every statement is parameterized; concurrency-sensitive transitions use conditional UPDATEs
/// so only one caller can win a claim/complete/expire/event race.
/// </summary>
public sealed class PostgresWorkflowStore : IWorkflowStore
{
    private static readonly SemaphoreSlim InstanceLockSlots = new(32, 32);
    private readonly Func<CancellationToken, Task<NpgsqlConnection>> _openConnection;
    private readonly AsyncLocal<WorkflowTransactionContext?> _ambientTransaction = new();

    private sealed class WorkflowTransactionContext(
        Guid instanceId,
        NpgsqlConnection connection,
        NpgsqlTransaction transaction)
    {
        public Guid InstanceId { get; } = instanceId;
        public NpgsqlConnection Connection { get; } = connection;
        public NpgsqlTransaction Transaction { get; } = transaction;
        public bool RollbackOnly { get; set; }
    }

    private sealed class WorkflowConnectionLease(NpgsqlConnection connection, bool ownsConnection) : IAsyncDisposable
    {
        public NpgsqlConnection Connection { get; } = connection;

        public async ValueTask DisposeAsync()
        {
            if (ownsConnection)
                await Connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    public PostgresWorkflowStore(PostgresConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        _openConnection = connectionFactory.OpenConnectionAsync;
    }

    public PostgresWorkflowStore(string connectionString)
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

    public async Task<T> ExecuteWithInstanceLockAsync<T>(
        Guid instanceId,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var existingScope = _ambientTransaction.Value;
        if (existingScope is not null)
        {
            if (existingScope.InstanceId != instanceId)
                throw new InvalidOperationException("Nested workflow instance locks must target the same instance.");
            return await action(cancellationToken).ConfigureAwait(false);
        }

        await InstanceLockSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
                var connection = lease.Connection;
                await using var transaction = await connection
                    .BeginTransactionAsync(cancellationToken)
                    .ConfigureAwait(false);
                bool acquired;
                await using (var command = CreateCommand(
                           "SELECT pg_try_advisory_xact_lock(hashtextextended(@key, 0))",
                           connection,
                           transaction))
                {
                    command.Parameters.AddWithValue("key", $"workflow.instance:{instanceId:D}");
                    acquired = (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                        ?? false);
                }

                if (!acquired)
                {
                    await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromMilliseconds(10), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var transactionContext = new WorkflowTransactionContext(instanceId, connection, transaction);
                _ambientTransaction.Value = transactionContext;
                try
                {
                    var result = await action(cancellationToken).ConfigureAwait(false);
                    if (transactionContext.RollbackOnly)
                        throw new InvalidOperationException("The workflow store transaction was marked rollback-only.");
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return result;
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
                finally
                {
                    _ambientTransaction.Value = null;
                }
            }
        }
        finally
        {
            InstanceLockSlots.Release();
        }
    }

    public async Task<IReadOnlyList<Guid>> ListRecoverableInstanceIdsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT DISTINCT i.id
            FROM workflow.instance AS i
            WHERE (
                    i.status = 'Running'
                    AND NOT EXISTS (
                        SELECT 1
                        FROM workflow.event_inbox AS active_event
                        WHERE active_event.instance_id = i.id
                          AND active_event.status <> 'Completed'
                    )
                  )
               OR (
                    i.status = 'Waiting'
                    AND (
                        EXISTS (
                            SELECT 1
                            FROM workflow.human_task AS t
                            WHERE t.instance_id = i.id
                              AND t.step_id = i.current_step_id
                              AND (
                                    t.status IN ('Completed', 'Rejected', 'Expired', 'Cancelled')
                                    OR (
                                        t.status IN ('Pending', 'Claimed')
                                        AND t.due_at IS NOT NULL
                                        AND t.due_at <= @now
                                    )
                                  )
                        )
                        OR EXISTS (
                            SELECT 1
                            FROM workflow.wait_state AS w
                            WHERE w.instance_id = i.id
                              AND w.step_id = i.current_step_id
                              AND (
                                    w.status IN ('Completed', 'Expired', 'Cancelled')
                                    OR (
                                        w.status = 'Waiting'
                                        AND w.due_at IS NOT NULL
                                        AND w.due_at <= @now
                                    )
                                  )
                        )
                    )
               )
               OR (
                    i.status IN ('Running', 'Waiting', 'Completed')
                    AND EXISTS (
                    SELECT 1
                    FROM workflow.event_inbox AS e
                    WHERE e.instance_id = i.id
                      AND e.status <> 'Completed'
                      AND e.next_attempt_at <= @now
                      AND (e.lease_until IS NULL OR e.lease_until <= @now)
                    )
               )
            ORDER BY i.id
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    public async Task CreateInstanceAsync(WorkflowInstance instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        const string sql = """
            INSERT INTO workflow.instance
                (id, application_id, workflow_id, workflow_version, business_key, operation_execution_id, target_entity_id,
                 target_record_id, status, current_step_id, context, principal_id, active_department_id,
                 correlation_id, created_at, updated_at, completed_at)
            VALUES
                (@id, @application_id, @workflow_id, @workflow_version, @business_key, @operation_execution_id, @target_entity_id,
                 @target_record_id, @status, @current_step_id, @context, @principal_id, @active_department_id,
                 @correlation_id, @created_at, @updated_at, @completed_at)
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = instance.Id });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = instance.ApplicationDbId });
        command.Parameters.Add(new NpgsqlParameter("workflow_id", NpgsqlDbType.Varchar) { Value = instance.WorkflowId });
        command.Parameters.Add(new NpgsqlParameter("workflow_version", NpgsqlDbType.Integer) { Value = instance.WorkflowVersion });
        AddNullableVarchar(command, "business_key", instance.BusinessKey);
        AddNullableUuid(command, "operation_execution_id", instance.OperationExecutionId);
        AddNullableVarchar(command, "target_entity_id", instance.TargetEntityId);
        AddNullableUuid(command, "target_record_id", instance.TargetRecordId);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = instance.Status });
        AddNullableVarchar(command, "current_step_id", instance.CurrentStepId);
        AddJson(command, "context", instance.Context ?? EmptyObject());
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = instance.PrincipalId });
        AddNullableUuid(command, "active_department_id", instance.ActiveDepartmentId);
        command.Parameters.Add(new NpgsqlParameter("correlation_id", NpgsqlDbType.Varchar) { Value = instance.CorrelationId });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = instance.CreatedAt });
        command.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = instance.UpdatedAt });
        AddNullableTimestamp(command, "completed_at", instance.CompletedAt);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> TryCreateInstanceAsync(
        WorkflowInstance instance,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (instance.OperationExecutionId is null)
        {
            throw new ArgumentException("Operation execution id is required for idempotent workflow acceptance.", nameof(instance));
        }

        const string sql = """
            INSERT INTO workflow.instance
                (id, application_id, workflow_id, workflow_version, business_key, operation_execution_id, target_entity_id,
                 target_record_id, status, current_step_id, context, principal_id, active_department_id,
                 correlation_id, created_at, updated_at, completed_at)
            VALUES
                (@id, @application_id, @workflow_id, @workflow_version, @business_key, @operation_execution_id, @target_entity_id,
                 @target_record_id, @status, @current_step_id, @context, @principal_id, @active_department_id,
                 @correlation_id, @created_at, @updated_at, @completed_at)
            ON CONFLICT (operation_execution_id) WHERE operation_execution_id IS NOT NULL DO NOTHING
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = instance.Id });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = instance.ApplicationDbId });
        command.Parameters.Add(new NpgsqlParameter("workflow_id", NpgsqlDbType.Varchar) { Value = instance.WorkflowId });
        command.Parameters.Add(new NpgsqlParameter("workflow_version", NpgsqlDbType.Integer) { Value = instance.WorkflowVersion });
        AddNullableVarchar(command, "business_key", instance.BusinessKey);
        AddNullableUuid(command, "operation_execution_id", instance.OperationExecutionId);
        AddNullableVarchar(command, "target_entity_id", instance.TargetEntityId);
        AddNullableUuid(command, "target_record_id", instance.TargetRecordId);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = instance.Status });
        AddNullableVarchar(command, "current_step_id", instance.CurrentStepId);
        AddJson(command, "context", instance.Context ?? EmptyObject());
        command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = instance.PrincipalId });
        AddNullableUuid(command, "active_department_id", instance.ActiveDepartmentId);
        command.Parameters.Add(new NpgsqlParameter("correlation_id", NpgsqlDbType.Varchar) { Value = instance.CorrelationId });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = instance.CreatedAt });
        command.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = instance.UpdatedAt });
        AddNullableTimestamp(command, "completed_at", instance.CompletedAt);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task<WorkflowInstance?> GetInstanceAsync(Guid instanceId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, application_id, workflow_id, workflow_version, business_key, target_entity_id,
                   target_record_id, status, current_step_id, context::text, principal_id,
                   active_department_id, correlation_id, created_at, updated_at, completed_at,
                   operation_execution_id
            FROM workflow.instance
            WHERE id = @id
            LIMIT 1
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = instanceId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return ReadInstance(reader);
    }

    public async Task<WorkflowInstance?> GetInstanceByOperationExecutionIdAsync(
        Guid operationExecutionId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, application_id, workflow_id, workflow_version, business_key, target_entity_id,
                   target_record_id, status, current_step_id, context::text, principal_id,
                   active_department_id, correlation_id, created_at, updated_at, completed_at,
                   operation_execution_id
            FROM workflow.instance
            WHERE operation_execution_id = @operation_execution_id
            LIMIT 1
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("operation_execution_id", NpgsqlDbType.Uuid) { Value = operationExecutionId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return ReadInstance(reader);
    }

    public async Task UpdateInstanceAsync(WorkflowInstance instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        const string sql = """
            UPDATE workflow.instance
            SET workflow_version = @workflow_version,
                status = @status,
                current_step_id = @current_step_id,
                context = @context,
                updated_at = @updated_at,
                completed_at = @completed_at
            WHERE id = @id
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("workflow_version", NpgsqlDbType.Integer) { Value = instance.WorkflowVersion });
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = instance.Status });
        AddNullableVarchar(command, "current_step_id", instance.CurrentStepId);
        AddJson(command, "context", instance.Context ?? EmptyObject());
        command.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = instance.UpdatedAt });
        AddNullableTimestamp(command, "completed_at", instance.CompletedAt);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = instance.Id });
        var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected != 1)
        {
            throw new WorkflowException(
                WorkflowErrorCodes.InstanceNotFound,
                $"Workflow instance '{instance.Id:D}' was not found for update.",
                404);
        }
    }

    public async Task CreateHumanTaskAsync(HumanTask task, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        const string sql = """
            INSERT INTO workflow.human_task
                (id, instance_id, step_id, title, description, assignee_principal_id,
                 candidate_roles, candidate_departments, status, input_schema, input, result,
                 due_at, priority, created_at, claimed_at, claimed_by, completed_at, completed_by, version)
            VALUES
                (@id, @instance_id, @step_id, @title, @description, @assignee_principal_id,
                 @candidate_roles, @candidate_departments, @status, @input_schema, @input, @result,
                 @due_at, @priority, @created_at, @claimed_at, @claimed_by, @completed_at, @completed_by, @version)
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = task.Id });
        command.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = task.InstanceId });
        command.Parameters.Add(new NpgsqlParameter("step_id", NpgsqlDbType.Varchar) { Value = task.StepId });
        command.Parameters.Add(new NpgsqlParameter("title", NpgsqlDbType.Varchar) { Value = task.Title });
        AddNullableText(command, "description", task.Description);
        AddNullableUuid(command, "assignee_principal_id", task.AssigneePrincipalId);
        AddJsonText(command, "candidate_roles", JsonSerializer.Serialize(task.CandidateRoles ?? []));
        AddJsonText(command, "candidate_departments", JsonSerializer.Serialize(task.CandidateDepartments ?? []));
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = task.Status });
        AddNullableJson(command, "input_schema", task.InputSchema);
        AddNullableJson(command, "input", task.Input);
        AddNullableJson(command, "result", task.Result);
        AddNullableTimestamp(command, "due_at", task.DueAt);
        command.Parameters.Add(new NpgsqlParameter("priority", NpgsqlDbType.Integer) { Value = task.Priority });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = task.CreatedAt });
        AddNullableTimestamp(command, "claimed_at", task.ClaimedAt);
        AddNullableUuid(command, "claimed_by", task.ClaimedBy);
        AddNullableTimestamp(command, "completed_at", task.CompletedAt);
        AddNullableUuid(command, "completed_by", task.CompletedBy);
        command.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Integer) { Value = task.Version });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorkflowOperationActionReceipt?> GetOperationActionReceiptAsync(
        Guid operationExecutionId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT operation_execution_id, application_id, task_id, action,
                   request_fingerprint, status, result, error_code,
                   created_at, updated_at, completed_at
            FROM workflow.operation_action_receipt
            WHERE operation_execution_id = @operation_execution_id
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(sql, lease.Connection);
        command.Parameters.Add(new NpgsqlParameter("operation_execution_id", NpgsqlDbType.Uuid) { Value = operationExecutionId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        return new WorkflowOperationActionReceipt(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetGuid(2),
            reader.GetString(3),
            reader.GetString(4).Trim(),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : ParseJson(reader.GetString(6)),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetFieldValue<DateTimeOffset>(8),
            reader.GetFieldValue<DateTimeOffset>(9),
            reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10));
    }

    public async Task<bool> TryCreateOperationActionReceiptAsync(
        WorkflowOperationActionReceipt receipt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var ambient = _ambientTransaction.Value
            ?? throw new InvalidOperationException("Workflow Operation action receipts must be written inside an instance-lock transaction.");
        if (receipt.OperationExecutionId == Guid.Empty
            || receipt.ApplicationId == Guid.Empty
            || receipt.TaskId == Guid.Empty
            || string.IsNullOrWhiteSpace(receipt.Action)
            || receipt.RequestFingerprint.Length != 64
            || !receipt.RequestFingerprint.All(static character =>
                character is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            throw new ArgumentException("Workflow Operation action receipt identity is invalid.", nameof(receipt));
        }

        const string taskScopeSql = """
            SELECT EXISTS (
                SELECT 1 FROM workflow.human_task
                WHERE id = @task_id AND instance_id = @instance_id
            )
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        await using (var scopeCommand = CreateCommand(taskScopeSql, lease.Connection))
        {
            scopeCommand.Parameters.Add(new NpgsqlParameter("task_id", NpgsqlDbType.Uuid) { Value = receipt.TaskId });
            scopeCommand.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = ambient.InstanceId });
            if (!Convert.ToBoolean(await scopeCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)))
                throw new InvalidOperationException("Workflow Operation action receipt task is outside the ambient instance lock.");
        }

        const string sql = """
            INSERT INTO workflow.operation_action_receipt
                (operation_execution_id, application_id, task_id, action, request_fingerprint,
                 status, result, error_code, created_at, updated_at, completed_at)
            VALUES
                (@operation_execution_id, @application_id, @task_id, @action, @request_fingerprint,
                 'Pending', NULL, NULL, @created_at, @updated_at, NULL)
            ON CONFLICT (operation_execution_id) DO NOTHING
            """;
        await using var command = CreateCommand(sql, lease.Connection);
        command.Parameters.Add(new NpgsqlParameter("operation_execution_id", NpgsqlDbType.Uuid) { Value = receipt.OperationExecutionId });
        command.Parameters.Add(new NpgsqlParameter("application_id", NpgsqlDbType.Uuid) { Value = receipt.ApplicationId });
        command.Parameters.Add(new NpgsqlParameter("task_id", NpgsqlDbType.Uuid) { Value = receipt.TaskId });
        command.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Varchar) { Value = receipt.Action });
        command.Parameters.Add(new NpgsqlParameter("request_fingerprint", NpgsqlDbType.Varchar) { Value = receipt.RequestFingerprint });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = receipt.CreatedAt });
        command.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = receipt.UpdatedAt });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task CompleteOperationActionReceiptAsync(
        Guid operationExecutionId,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default)
    {
        var ambient = _ambientTransaction.Value
            ?? throw new InvalidOperationException("Workflow Operation action receipts must be completed inside an instance-lock transaction.");
        const string sql = """
            UPDATE workflow.operation_action_receipt AS receipt
            SET status = 'Completed',
                result = @result,
                error_code = NULL,
                updated_at = @completed_at,
                completed_at = @completed_at
            WHERE receipt.operation_execution_id = @operation_execution_id
              AND receipt.status = 'Pending'
              AND EXISTS (
                  SELECT 1 FROM workflow.human_task AS task
                  WHERE task.id = receipt.task_id
                    AND task.instance_id = @instance_id
              )
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(sql, lease.Connection);
        AddNullableJson(command, "result", result);
        command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz) { Value = completedAt });
        command.Parameters.Add(new NpgsqlParameter("operation_execution_id", NpgsqlDbType.Uuid) { Value = operationExecutionId });
        command.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = ambient.InstanceId });
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("Workflow Operation action receipt was not pending when completion was recorded.");
    }

    public async Task<HumanTask?> GetHumanTaskAsync(Guid taskId, CancellationToken cancellationToken = default)
    {
        const string sql = HumanTaskSelect + " WHERE id = @id LIMIT 1";
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = taskId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadHumanTask(reader)
            : null;
    }

    public async Task<HumanTask?> GetHumanTaskByStepAsync(
        Guid instanceId,
        string stepId,
        CancellationToken cancellationToken = default)
    {
        const string sql = HumanTaskSelect + " WHERE instance_id = @instance_id AND step_id = @step_id LIMIT 1";
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = instanceId });
        command.Parameters.Add(new NpgsqlParameter("step_id", NpgsqlDbType.Varchar) { Value = stepId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadHumanTask(reader)
            : null;
    }

    public async Task<IReadOnlyList<HumanTask>> ListHumanTasksAsync(
        Guid instanceId,
        CancellationToken cancellationToken = default)
    {
        const string sql = HumanTaskSelect + " WHERE instance_id = @instance_id ORDER BY created_at ASC, id ASC";
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = instanceId });
        return await ReadHumanTasksAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<HumanTask>> ListHumanTasksAsync(
        string? status,
        CancellationToken cancellationToken = default)
    {
        const string sql = HumanTaskSelect
            + " WHERE (@status IS NULL OR status = @status) ORDER BY created_at ASC, id ASC";
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        AddNullableVarchar(command, "status", status);
        return await ReadHumanTasksAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> TryClaimHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        DateTimeOffset claimedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.human_task
            SET status = 'Claimed',
                version = version + 1,
                assignee_principal_id = @principal_id,
                claimed_by = @principal_id,
                claimed_at = @claimed_at
            WHERE id = @id
              AND status = 'Pending'
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = principalId });
                command.Parameters.Add(new NpgsqlParameter("claimed_at", NpgsqlDbType.TimestampTz) { Value = claimedAt });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = taskId });
            },
            cancellationToken);

    public Task<bool> TryCompleteHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.human_task
            SET status = 'Completed',
                version = version + 1,
                result = @result,
                completed_at = @completed_at,
                completed_by = @principal_id
            WHERE id = @id
              AND status = 'Claimed'
            """,
            command =>
            {
                AddNullableJson(command, "result", result);
                command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz) { Value = completedAt });
                command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = principalId });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = taskId });
            },
            cancellationToken);

    public Task<bool> TryRejectHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.human_task
            SET status = 'Rejected',
                version = version + 1,
                result = @result,
                completed_at = @completed_at,
                completed_by = @principal_id
            WHERE id = @id
              AND status IN ('Pending', 'Claimed')
            """,
            command =>
            {
                AddNullableJson(command, "result", result);
                command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz) { Value = completedAt });
                command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = principalId });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = taskId });
            },
            cancellationToken);

    public Task<bool> TryTransferHumanTaskAsync(
        Guid taskId,
        Guid toPrincipalId,
        DateTimeOffset claimedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.human_task
            SET status = 'Claimed',
                version = version + 1,
                assignee_principal_id = @to_principal_id,
                claimed_by = @to_principal_id,
                claimed_at = @claimed_at
            WHERE id = @id
              AND status IN ('Pending', 'Claimed')
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("to_principal_id", NpgsqlDbType.Uuid) { Value = toPrincipalId });
                command.Parameters.Add(new NpgsqlParameter("claimed_at", NpgsqlDbType.TimestampTz) { Value = claimedAt });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = taskId });
            },
            cancellationToken);

    public Task<bool> TryClaimHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        int expectedVersion,
        DateTimeOffset claimedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.human_task
            SET status = 'Claimed',
                version = version + 1,
                assignee_principal_id = @principal_id,
                claimed_by = @principal_id,
                claimed_at = @claimed_at
            WHERE id = @id
              AND version = @expected_version
              AND status = 'Pending'
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = principalId });
                command.Parameters.Add(new NpgsqlParameter("claimed_at", NpgsqlDbType.TimestampTz) { Value = claimedAt });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = taskId });
                command.Parameters.Add(new NpgsqlParameter("expected_version", NpgsqlDbType.Integer) { Value = expectedVersion });
            },
            cancellationToken);

    public Task<bool> TryCompleteHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        int expectedVersion,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.human_task
            SET status = 'Completed',
                version = version + 1,
                result = @result,
                completed_at = @completed_at,
                completed_by = @principal_id
            WHERE id = @id
              AND version = @expected_version
              AND status = 'Claimed'
            """,
            command =>
            {
                AddNullableJson(command, "result", result);
                command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz) { Value = completedAt });
                command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = principalId });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = taskId });
                command.Parameters.Add(new NpgsqlParameter("expected_version", NpgsqlDbType.Integer) { Value = expectedVersion });
            },
            cancellationToken);

    public Task<bool> TryRejectHumanTaskAsync(
        Guid taskId,
        Guid principalId,
        int expectedVersion,
        JsonElement? result,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.human_task
            SET status = 'Rejected',
                version = version + 1,
                result = @result,
                completed_at = @completed_at,
                completed_by = @principal_id
            WHERE id = @id
              AND version = @expected_version
              AND status IN ('Pending', 'Claimed')
            """,
            command =>
            {
                AddNullableJson(command, "result", result);
                command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz) { Value = completedAt });
                command.Parameters.Add(new NpgsqlParameter("principal_id", NpgsqlDbType.Uuid) { Value = principalId });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = taskId });
                command.Parameters.Add(new NpgsqlParameter("expected_version", NpgsqlDbType.Integer) { Value = expectedVersion });
            },
            cancellationToken);

    public Task<bool> TryTransferHumanTaskAsync(
        Guid taskId,
        Guid toPrincipalId,
        int expectedVersion,
        DateTimeOffset claimedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.human_task
            SET status = 'Claimed',
                version = version + 1,
                assignee_principal_id = @to_principal_id,
                claimed_by = @to_principal_id,
                claimed_at = @claimed_at
            WHERE id = @id
              AND version = @expected_version
              AND status IN ('Pending', 'Claimed')
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("to_principal_id", NpgsqlDbType.Uuid) { Value = toPrincipalId });
                command.Parameters.Add(new NpgsqlParameter("claimed_at", NpgsqlDbType.TimestampTz) { Value = claimedAt });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = taskId });
                command.Parameters.Add(new NpgsqlParameter("expected_version", NpgsqlDbType.Integer) { Value = expectedVersion });
            },
            cancellationToken);

    public Task<bool> TryExpireHumanTaskAsync(
        Guid taskId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.human_task
            SET status = 'Expired',
                version = version + 1,
                completed_at = @now
            WHERE id = @id
              AND status IN ('Pending', 'Claimed')
              AND due_at IS NOT NULL
              AND due_at <= @now
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = taskId });
            },
            cancellationToken);

    public Task<bool> TryCancelHumanTaskAsync(
        Guid taskId,
        DateTimeOffset cancelledAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.human_task
            SET status = 'Cancelled',
                version = version + 1,
                completed_at = @cancelled_at
            WHERE id = @id
              AND status IN ('Pending', 'Claimed')
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("cancelled_at", NpgsqlDbType.TimestampTz) { Value = cancelledAt });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = taskId });
            },
            cancellationToken);

    public async Task<IReadOnlyList<HumanTask>> ListDueHumanTasksAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        const string sql = HumanTaskSelect
            + """
             WHERE status IN ('Pending', 'Claimed')
               AND due_at IS NOT NULL
               AND due_at <= @now
             ORDER BY due_at ASC, id ASC
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
        return await ReadHumanTasksAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateWaitStateAsync(WaitState waitState, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(waitState);
        const string sql = """
            INSERT INTO workflow.wait_state
                (id, instance_id, step_id, wait_type, event_name, due_at, status, created_at, completed_at)
            VALUES
                (@id, @instance_id, @step_id, @wait_type, @event_name, @due_at, @status, @created_at, @completed_at)
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = waitState.Id });
        command.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = waitState.InstanceId });
        command.Parameters.Add(new NpgsqlParameter("step_id", NpgsqlDbType.Varchar) { Value = waitState.StepId });
        command.Parameters.Add(new NpgsqlParameter("wait_type", NpgsqlDbType.Varchar) { Value = waitState.WaitType });
        AddNullableVarchar(command, "event_name", waitState.EventName);
        AddNullableTimestamp(command, "due_at", waitState.DueAt);
        command.Parameters.Add(new NpgsqlParameter("status", NpgsqlDbType.Varchar) { Value = waitState.Status });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = waitState.CreatedAt });
        AddNullableTimestamp(command, "completed_at", waitState.CompletedAt);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<WaitState?> GetWaitStateAsync(
        Guid instanceId,
        string stepId,
        CancellationToken cancellationToken = default)
    {
        const string sql = WaitStateSelect + " WHERE instance_id = @instance_id AND step_id = @step_id LIMIT 1";
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = instanceId });
        command.Parameters.Add(new NpgsqlParameter("step_id", NpgsqlDbType.Varchar) { Value = stepId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadWaitState(reader)
            : null;
    }

    public async Task<IReadOnlyList<WaitState>> ListWaitStatesAsync(
        Guid instanceId,
        CancellationToken cancellationToken = default)
    {
        const string sql = WaitStateSelect + " WHERE instance_id = @instance_id ORDER BY created_at ASC, id ASC";
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = instanceId });
        return await ReadWaitStatesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<WaitState>> ListDueWaitStatesAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        const string sql = WaitStateSelect
            + """
             WHERE status = 'Waiting'
               AND due_at IS NOT NULL
               AND due_at <= @now
             ORDER BY due_at ASC, id ASC
            """;
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
        return await ReadWaitStatesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> TryCompleteWaitStateAsync(
        Guid waitId,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.wait_state
            SET status = 'Completed',
                completed_at = @completed_at
            WHERE id = @id
              AND status = 'Waiting'
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz) { Value = completedAt });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = waitId });
            },
            cancellationToken);

    public Task<bool> TryExpireWaitStateAsync(
        Guid waitId,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.wait_state
            SET status = 'Expired',
                completed_at = @completed_at
            WHERE id = @id
              AND status = 'Waiting'
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz) { Value = completedAt });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = waitId });
            },
            cancellationToken);

    public Task<bool> TryCancelWaitStateAsync(
        Guid waitId,
        DateTimeOffset cancelledAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.wait_state
            SET status = 'Cancelled',
                completed_at = @cancelled_at
            WHERE id = @id
              AND status = 'Waiting'
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("cancelled_at", NpgsqlDbType.TimestampTz) { Value = cancelledAt });
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = waitId });
            },
            cancellationToken);

    public async Task<WorkflowEventReceipt> ReceiveEventAsync(
        Guid instanceId,
        Guid waitId,
        string stepId,
        string source,
        string eventId,
        JsonElement? payload,
        DateTimeOffset receivedAt,
        CancellationToken cancellationToken = default)
    {
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        var created = false;
        await using (var command = CreateCommand(
            """
            INSERT INTO workflow.event_inbox
                (id, instance_id, wait_id, step_id, source, event_id, payload,
                 status, next_attempt_at, received_at, updated_at)
            VALUES
                (@id, @instance_id, @wait_id, @step_id, @source, @event_id, @payload,
                 'Received', @received_at, @received_at, @received_at)
            ON CONFLICT (instance_id, step_id, source, event_id) DO NOTHING
            RETURNING id
            """,
            connection))
        {
            var newId = Guid.NewGuid();
            command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = newId });
            command.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = instanceId });
            command.Parameters.Add(new NpgsqlParameter("wait_id", NpgsqlDbType.Uuid) { Value = waitId });
            command.Parameters.Add(new NpgsqlParameter("step_id", NpgsqlDbType.Varchar) { Value = stepId });
            command.Parameters.Add(new NpgsqlParameter("source", NpgsqlDbType.Varchar) { Value = source });
            command.Parameters.Add(new NpgsqlParameter("event_id", NpgsqlDbType.Varchar) { Value = eventId });
            AddNullableJson(command, "payload", payload);
            command.Parameters.Add(new NpgsqlParameter("received_at", NpgsqlDbType.TimestampTz) { Value = receivedAt });
            created = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid;
        }

        await using var select = CreateCommand(
            EventInboxSelect
            + " WHERE instance_id = @instance_id AND step_id = @step_id AND source = @source AND event_id = @event_id",
            connection);
        select.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = instanceId });
        select.Parameters.Add(new NpgsqlParameter("step_id", NpgsqlDbType.Varchar) { Value = stepId });
        select.Parameters.Add(new NpgsqlParameter("source", NpgsqlDbType.Varchar) { Value = source });
        select.Parameters.Add(new NpgsqlParameter("event_id", NpgsqlDbType.Varchar) { Value = eventId });
        await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The received workflow event could not be reloaded.");
        }

        var record = ReadEventInbox(reader);
        return new WorkflowEventReceipt(record, created);
    }

    public async Task<WorkflowInboxEventRecord?> GetEventAsync(
        Guid eventRecordId,
        CancellationToken cancellationToken = default)
    {
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(EventInboxSelect + " WHERE id = @id", connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = eventRecordId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadEventInbox(reader)
            : null;
    }

    public async Task<WorkflowInboxEventRecord?> TryClaimEventAsync(
        Guid eventRecordId,
        string owner,
        DateTimeOffset now,
        DateTimeOffset leaseUntil,
        CancellationToken cancellationToken = default)
    {
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(
            """
            UPDATE workflow.event_inbox
            SET lease_owner = @owner,
                lease_until = @lease_until,
                status = CASE
                    WHEN status IN ('Received', 'Retry') THEN 'Processing'
                    ELSE status
                END,
                attempt_count = attempt_count + CASE
                    WHEN status IN ('Received', 'Retry') THEN 1
                    ELSE 0
                END,
                updated_at = @now
            WHERE id = @id
              AND status <> 'Completed'
              AND (
                    lease_owner = @owner
                    OR lease_until IS NULL
                    OR lease_until <= @now
                  )
              AND (
                    status IN ('Processing', 'WaitUpdated', 'Advancing')
                    OR (
                        status IN ('Received', 'Retry')
                        AND next_attempt_at <= @now
                    )
                  )
            RETURNING
            """ + " " + EventInboxColumns,
            connection);
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = eventRecordId });
        command.Parameters.Add(new NpgsqlParameter("owner", NpgsqlDbType.Varchar) { Value = owner });
        command.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now });
        command.Parameters.Add(new NpgsqlParameter("lease_until", NpgsqlDbType.TimestampTz) { Value = leaseUntil });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadEventInbox(reader)
            : null;
    }

    public async Task<bool> TryCompleteWaitForEventAsync(
        Guid eventRecordId,
        Guid waitId,
        string owner,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default)
    {
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        var ownsTransaction = _ambientTransaction.Value is null;
        var transaction = _ambientTransaction.Value?.Transaction;
        if (transaction is null)
            transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        async Task RollbackIfOwnedAsync()
        {
            if (ownsTransaction)
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await using var eventLock = CreateCommand(
                "SELECT lease_owner, status FROM workflow.event_inbox WHERE id = @id FOR UPDATE",
                connection,
                transaction);
            eventLock.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = eventRecordId });
            await using var eventReader = await eventLock.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var hasEvent = await eventReader.ReadAsync(cancellationToken).ConfigureAwait(false);
            var eventOwner = hasEvent && !eventReader.IsDBNull(0) ? eventReader.GetString(0) : null;
            var eventStatus = hasEvent ? eventReader.GetString(1) : null;
            await eventReader.DisposeAsync();
            if (!hasEvent
                || eventOwner != owner
                || eventStatus == WorkflowContractConstants.EventInboxStatusCompleted)
            {
                await RollbackIfOwnedAsync().ConfigureAwait(false);
                return false;
            }

            await using var waitLock = CreateCommand(
                "SELECT status, completed_by_event_id FROM workflow.wait_state WHERE id = @id FOR UPDATE",
                connection,
                transaction);
            waitLock.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = waitId });
            await using var waitReader = await waitLock.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            var hasWait = await waitReader.ReadAsync(cancellationToken).ConfigureAwait(false);
            var waitStatus = hasWait ? waitReader.GetString(0) : null;
            var completedBy = hasWait && !waitReader.IsDBNull(1) ? waitReader.GetGuid(1) : (Guid?)null;
            await waitReader.DisposeAsync();
            if (!hasWait)
            {
                await RollbackIfOwnedAsync().ConfigureAwait(false);
                return false;
            }

            if (waitStatus == WorkflowContractConstants.WaitStatusWaiting)
            {
                await using var completeWait = CreateCommand(
                    """
                    UPDATE workflow.wait_state
                    SET status = 'Completed',
                        completed_at = @completed_at,
                        completed_by_event_id = @event_id
                    WHERE id = @id AND status = 'Waiting'
                    """,
                    connection,
                    transaction);
                completeWait.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz) { Value = completedAt });
                completeWait.Parameters.Add(new NpgsqlParameter("event_id", NpgsqlDbType.Uuid) { Value = eventRecordId });
                completeWait.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = waitId });
                if (await completeWait.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                {
                    await RollbackIfOwnedAsync().ConfigureAwait(false);
                    return false;
                }
            }
            else if (waitStatus != WorkflowContractConstants.WaitStatusCompleted || completedBy != eventRecordId)
            {
                await RollbackIfOwnedAsync().ConfigureAwait(false);
                return false;
            }

            await using var updateEvent = CreateCommand(
                """
                UPDATE workflow.event_inbox
                SET status = 'WaitUpdated', updated_at = @updated_at, last_error = NULL
                WHERE id = @id AND lease_owner = @owner AND status <> 'Completed'
                """,
                connection,
                transaction);
            updateEvent.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = completedAt });
            updateEvent.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = eventRecordId });
            updateEvent.Parameters.Add(new NpgsqlParameter("owner", NpgsqlDbType.Varchar) { Value = owner });
            if (await updateEvent.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                if (!ownsTransaction)
                {
                    if (_ambientTransaction.Value is { } ambient)
                        ambient.RollbackOnly = true;
                    throw new InvalidOperationException("The workflow wait was completed but its event inbox state could not be advanced.");
                }
                await RollbackIfOwnedAsync().ConfigureAwait(false);
                return false;
            }

            if (ownsTransaction)
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch
        {
            if (ownsTransaction)
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        finally
        {
            if (ownsTransaction)
                await transaction.DisposeAsync().ConfigureAwait(false);
        }
    }

    public Task<bool> TryTransitionEventAsync(
        Guid eventRecordId,
        string owner,
        string fromStatus,
        string toStatus,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.event_inbox
            SET status = @to_status, updated_at = @updated_at, last_error = NULL
            WHERE id = @id AND lease_owner = @owner AND status = @from_status
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = eventRecordId });
                command.Parameters.Add(new NpgsqlParameter("owner", NpgsqlDbType.Varchar) { Value = owner });
                command.Parameters.Add(new NpgsqlParameter("from_status", NpgsqlDbType.Varchar) { Value = fromStatus });
                command.Parameters.Add(new NpgsqlParameter("to_status", NpgsqlDbType.Varchar) { Value = toStatus });
                command.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = updatedAt });
            },
            cancellationToken);

    public Task<bool> TryCompleteEventAsync(
        Guid eventRecordId,
        string owner,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.event_inbox
            SET status = 'Completed',
                completed_at = @completed_at,
                updated_at = @completed_at,
                lease_owner = NULL,
                lease_until = NULL,
                last_error = NULL
            WHERE id = @id
              AND lease_owner = @owner
              AND status <> 'Completed'
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = eventRecordId });
                command.Parameters.Add(new NpgsqlParameter("owner", NpgsqlDbType.Varchar) { Value = owner });
                command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz) { Value = completedAt });
            },
            cancellationToken);

    public Task<bool> TryMarkEventForRetryAsync(
        Guid eventRecordId,
        string owner,
        string error,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken = default) =>
        ExecuteConditionalAsync(
            """
            UPDATE workflow.event_inbox
            SET status = 'Retry',
                last_error = @error,
                next_attempt_at = @next_attempt_at,
                updated_at = @updated_at,
                lease_owner = NULL,
                lease_until = NULL
            WHERE id = @id AND lease_owner = @owner AND status <> 'Completed'
            """,
            command =>
            {
                command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = eventRecordId });
                command.Parameters.Add(new NpgsqlParameter("owner", NpgsqlDbType.Varchar) { Value = owner });
                command.Parameters.Add(new NpgsqlParameter("error", NpgsqlDbType.Text) { Value = error });
                command.Parameters.Add(new NpgsqlParameter("next_attempt_at", NpgsqlDbType.TimestampTz) { Value = nextAttemptAt });
                command.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = updatedAt });
            },
            cancellationToken);

    public async Task<IReadOnlyList<WorkflowInboxEventRecord>> ListInboxEventsAsync(
        Guid instanceId,
        CancellationToken cancellationToken = default)
    {
        const string sql = EventInboxSelect
            + " WHERE instance_id = @instance_id ORDER BY received_at ASC, id ASC";
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        command.Parameters.Add(new NpgsqlParameter("instance_id", NpgsqlDbType.Uuid) { Value = instanceId });
        var rows = new List<WorkflowInboxEventRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(ReadEventInbox(reader));
        }

        return rows;
    }

    private const string HumanTaskSelect = """
        SELECT id, instance_id, step_id, title, description, assignee_principal_id,
               candidate_roles::text, candidate_departments::text, status, input_schema::text,
               input::text, result::text, due_at, priority, created_at, claimed_at, claimed_by,
               completed_at, completed_by, version
        FROM workflow.human_task
        """;

    private const string WaitStateSelect = """
        SELECT id, instance_id, step_id, wait_type, event_name, due_at, status, created_at,
               completed_at, completed_by_event_id
        FROM workflow.wait_state
        """;

    private const string EventInboxColumns = """
        id, instance_id, wait_id, step_id, source, event_id, payload::text, status,
        attempt_count, next_attempt_at, lease_owner, lease_until, last_error,
        received_at, updated_at, completed_at
        """;

    private const string EventInboxSelect = "SELECT " + EventInboxColumns + " FROM workflow.event_inbox";

    private async Task<WorkflowConnectionLease> OpenConnectionLeaseAsync(CancellationToken cancellationToken)
    {
        var ambient = _ambientTransaction.Value;
        if (ambient is not null)
            return new WorkflowConnectionLease(ambient.Connection, ownsConnection: false);

        var connection = await _openConnection(cancellationToken).ConfigureAwait(false);
        return new WorkflowConnectionLease(connection, ownsConnection: true);
    }

    private NpgsqlCommand CreateCommand(string commandText, NpgsqlConnection connection)
    {
        var ambient = _ambientTransaction.Value;
        var transaction = ambient is not null && ReferenceEquals(ambient.Connection, connection)
            ? ambient.Transaction
            : null;
        return new NpgsqlCommand(commandText, connection, transaction);
    }

    private static NpgsqlCommand CreateCommand(
        string commandText,
        NpgsqlConnection connection,
        NpgsqlTransaction transaction) =>
        new(commandText, connection, transaction);

    private async Task<bool> ExecuteConditionalAsync(
        string sql,
        Action<NpgsqlCommand> configure,
        CancellationToken cancellationToken)
    {
        await using var lease = await OpenConnectionLeaseAsync(cancellationToken).ConfigureAwait(false);
        var connection = lease.Connection;
        await using var command = CreateCommand(sql, connection);
        configure(command);
        var affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return affected == 1;
    }

    private static async Task<IReadOnlyList<HumanTask>> ReadHumanTasksAsync(
        NpgsqlCommand command,
        CancellationToken cancellationToken)
    {
        var rows = new List<HumanTask>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(ReadHumanTask(reader));
        }

        return rows;
    }

    private static async Task<IReadOnlyList<WaitState>> ReadWaitStatesAsync(
        NpgsqlCommand command,
        CancellationToken cancellationToken)
    {
        var rows = new List<WaitState>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(ReadWaitState(reader));
        }

        return rows;
    }

    private static WorkflowInstance ReadInstance(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetGuid(0),
        ApplicationDbId = reader.GetGuid(1),
        WorkflowId = reader.GetString(2),
        WorkflowVersion = reader.GetInt32(3),
        BusinessKey = reader.IsDBNull(4) ? null : reader.GetString(4),
        TargetEntityId = reader.IsDBNull(5) ? null : reader.GetString(5),
        TargetRecordId = reader.IsDBNull(6) ? null : reader.GetGuid(6),
        Status = reader.GetString(7),
        CurrentStepId = reader.IsDBNull(8) ? null : reader.GetString(8),
        Context = ParseJson(reader.GetString(9)),
        PrincipalId = reader.GetGuid(10),
        ActiveDepartmentId = reader.IsDBNull(11) ? null : reader.GetGuid(11),
        CorrelationId = reader.GetString(12),
        CreatedAt = reader.GetFieldValue<DateTimeOffset>(13),
        UpdatedAt = reader.GetFieldValue<DateTimeOffset>(14),
        CompletedAt = reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15),
        OperationExecutionId = reader.IsDBNull(16) ? null : reader.GetGuid(16)
    };

    private static HumanTask ReadHumanTask(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetGuid(0),
        InstanceId = reader.GetGuid(1),
        StepId = reader.GetString(2),
        Title = reader.GetString(3),
        Description = reader.IsDBNull(4) ? null : reader.GetString(4),
        AssigneePrincipalId = reader.IsDBNull(5) ? null : reader.GetGuid(5),
        CandidateRoles = DeserializeStringArray(reader.GetString(6)),
        CandidateDepartments = DeserializeStringArray(reader.GetString(7)),
        Status = reader.GetString(8),
        InputSchema = reader.IsDBNull(9) ? null : ParseJson(reader.GetString(9)),
        Input = reader.IsDBNull(10) ? null : ParseJson(reader.GetString(10)),
        Result = reader.IsDBNull(11) ? null : ParseJson(reader.GetString(11)),
        DueAt = reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12),
        Priority = reader.GetInt32(13),
        CreatedAt = reader.GetFieldValue<DateTimeOffset>(14),
        ClaimedAt = reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15),
        ClaimedBy = reader.IsDBNull(16) ? null : reader.GetGuid(16),
        CompletedAt = reader.IsDBNull(17) ? null : reader.GetFieldValue<DateTimeOffset>(17),
        CompletedBy = reader.IsDBNull(18) ? null : reader.GetGuid(18),
        Version = reader.GetInt32(19)
    };

    private static WaitState ReadWaitState(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetGuid(0),
        InstanceId = reader.GetGuid(1),
        StepId = reader.GetString(2),
        WaitType = reader.GetString(3),
        EventName = reader.IsDBNull(4) ? null : reader.GetString(4),
        DueAt = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
        Status = reader.GetString(6),
        CreatedAt = reader.GetFieldValue<DateTimeOffset>(7),
        CompletedAt = reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
        CompletedByEventId = reader.IsDBNull(9) ? null : reader.GetGuid(9)
    };

    private static WorkflowInboxEventRecord ReadEventInbox(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        reader.IsDBNull(2) ? null : reader.GetGuid(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.IsDBNull(6) ? null : ParseJson(reader.GetString(6)),
        reader.GetString(7),
        reader.GetInt32(8),
        reader.GetFieldValue<DateTimeOffset>(9),
        reader.IsDBNull(10) ? null : reader.GetString(10),
        reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
        reader.IsDBNull(12) ? null : reader.GetString(12),
        reader.GetFieldValue<DateTimeOffset>(13),
        reader.GetFieldValue<DateTimeOffset>(14),
        reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15));

    private static IReadOnlyList<string> DeserializeStringArray(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void AddJson(NpgsqlCommand command, string name, JsonElement value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(value)
        });

    private static void AddJsonText(NpgsqlCommand command, string name, string json) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = json });

    private static void AddNullableJson(NpgsqlCommand command, string name, JsonElement? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Jsonb)
        {
            Value = value.HasValue ? JsonSerializer.Serialize(value.Value) : DBNull.Value
        });

    private static void AddNullableUuid(NpgsqlCommand command, string name, Guid? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid)
        {
            Value = value.HasValue ? value.Value : DBNull.Value
        });

    private static void AddNullableVarchar(NpgsqlCommand command, string name, string? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Varchar)
        {
            Value = value is null ? DBNull.Value : value
        });

    private static void AddNullableText(NpgsqlCommand command, string name, string? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text)
        {
            Value = value is null ? DBNull.Value : value
        });

    private static void AddNullableTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.HasValue ? value.Value : DBNull.Value
        });

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}
