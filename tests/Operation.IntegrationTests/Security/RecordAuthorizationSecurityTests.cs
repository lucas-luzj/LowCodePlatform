using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Security;

public sealed class RecordAuthorizationSecurityTests : OperationApiTestBase
{
    [PostgresFact]
    public async Task I01_CurrentDepartment_RecordOwnedByOtherDepartment_Returns403WithoutSideEffects()
    {
        var otherDepartmentId = await Database.CreateDepartmentAsync("dept_record_scope_other", "其他部门");
        await UpdateRecordOwnershipAsync(OrderId, ownerDepartmentId: otherDepartmentId);
        await SaveOperatorPolicyAsync(RecordScopeAst.CurrentDepartment());

        using (var response = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, "rec-scope-i01", expectedVersion: 1)))
        {
            await AssertErrorAsync(response, 403, "OPERATION_FORBIDDEN");
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(otherDepartmentId, record.OwnerDepartmentId);
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I02_CurrentDepartment_RecordOwnedByActiveDepartment_Succeeds()
    {
        await SaveOperatorPolicyAsync(RecordScopeAst.CurrentDepartment());

        using (var response = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, "rec-scope-i02", expectedVersion: 1)))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var json = await ReadJsonAsync(response);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.False(json.GetProperty("idempotency_replayed").GetBoolean());
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I03_OwnedBySelf_AllowsOwnerAndDeniesOtherOwner()
    {
        await SaveOperatorPolicyAsync(RecordScopeAst.OwnedBySelf());

        var deniedOrderId = await CreateOrderAsync("SO-I03-OWNED-DENY", "draft");
        using (var denied = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(deniedOrderId, "rec-scope-i03-owned-deny", expectedVersion: 1)))
        {
            await AssertErrorAsync(denied, 403, "OPERATION_FORBIDDEN");
        }

        var deniedRecord = await Database.GetRecordStateAsync(deniedOrderId);
        Assert.Equal(1, deniedRecord!.Version);
        Assert.Equal("draft", ReadBusinessStatus(deniedRecord.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());

        var allowedOrderId = await CreateOrderAsync("SO-I03-OWNED-ALLOW", "draft");
        await UpdateRecordOwnershipAsync(allowedOrderId, ownerUserId: OperatorId);
        using (var allowed = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(allowedOrderId, "rec-scope-i03-owned-allow", expectedVersion: 1)))
        {
            Assert.Equal(200, (int)allowed.StatusCode);
            var json = await ReadJsonAsync(allowed);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
        }

        var allowedRecord = await Database.GetRecordStateAsync(allowedOrderId);
        Assert.Equal(2, allowedRecord!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(allowedRecord.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I03_CreatedBySelf_AllowsCreatorAndDeniesOtherCreator()
    {
        await SaveOperatorPolicyAsync(RecordScopeAst.CreatedBySelf());

        var deniedOrderId = await CreateOrderAsync("SO-I03-CREATED-DENY", "draft");
        using (var denied = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(deniedOrderId, "rec-scope-i03-created-deny", expectedVersion: 1)))
        {
            await AssertErrorAsync(denied, 403, "OPERATION_FORBIDDEN");
        }

        var deniedRecord = await Database.GetRecordStateAsync(deniedOrderId);
        Assert.Equal(1, deniedRecord!.Version);
        Assert.Equal("draft", ReadBusinessStatus(deniedRecord.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());

        var allowedOrderId = await CreateOrderAsync("SO-I03-CREATED-ALLOW", "draft");
        await UpdateRecordOwnershipAsync(allowedOrderId, createdBy: OperatorId);
        using (var allowed = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(allowedOrderId, "rec-scope-i03-created-allow", expectedVersion: 1)))
        {
            Assert.Equal(200, (int)allowed.StatusCode);
            var json = await ReadJsonAsync(allowed);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
        }

        var allowedRecord = await Database.GetRecordStateAsync(allowedOrderId);
        Assert.Equal(2, allowedRecord!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(allowedRecord.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresTheory]
    [InlineData(FieldPermissionLevel.Read)]
    [InlineData(FieldPermissionLevel.Hidden)]
    public async Task I04_FieldPolicyReadOrHidden_ModifyingField_Returns403FieldForbiddenWithoutPartialWrite(
        FieldPermissionLevel level)
    {
        await SaveOperatorPolicyAsync(
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["business_status"] = new FieldPolicyRule(level)
            });

        using (var response = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, $"rec-scope-i04-{level}", expectedVersion: 1)))
        {
            await AssertErrorAsync(response, 403, "OPERATION_FIELD_FORBIDDEN");
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I05_FieldPolicyEdit_ModifyingField_Succeeds()
    {
        // WriteOnly is intentionally no longer part of this success theory: an operation rule and
        // invariant reference business_status, and WriteOnly fields are never available as compute
        // inputs (P0 field authorization fix). WriteOnly denial is covered by
        // OperationFieldComputeAuthorizationTests.
        await SaveOperatorPolicyAsync(
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["business_status"] = new FieldPolicyRule(FieldPermissionLevel.Edit)
            });

        using (var response = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, "rec-scope-i05-edit", expectedVersion: 1)))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var json = await ReadJsonAsync(response);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.False(json.GetProperty("idempotency_replayed").GetBoolean());
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I06_ExistingIdempotencyRecord_RecordScopeNoLongerAllowed_ReplayDenied403()
    {
        const string key = "rec-scope-i06-replay";
        var body = BuildExecuteBody(OrderId, key, expectedVersion: 1);

        Guid executionId;
        using (var first = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            Assert.Equal(200, (int)first.StatusCode);
            var json = await ReadJsonAsync(first);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.False(json.GetProperty("idempotency_replayed").GetBoolean());
            executionId = json.GetProperty("execution_id").GetGuid();
        }

        var otherDepartmentId = await Database.CreateDepartmentAsync("dept_record_scope_i06", "其他部门");
        await UpdateRecordOwnershipAsync(OrderId, ownerDepartmentId: otherDepartmentId);
        await SaveOperatorPolicyAsync(RecordScopeAst.CurrentDepartment());

        using (var replay = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            var error = await AssertErrorAsync(replay, 403, "OPERATION_FORBIDDEN");
            Assert.False(error.TryGetProperty("execution_id", out _));
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());

        var executions = await Database.ListExecutionsAsync();
        Assert.Equal(executionId, Assert.Single(executions).Id);
    }

    [PostgresFact]
    public async Task I07_Replay_ReprojectsOutputAndEventsUsingCurrentFieldReadPolicy()
    {
        const string key = "rec-scope-i07-read-policy";
        var body = BuildExecuteBody(OrderId, key, expectedVersion: 1);
        await SaveOperatorPolicyAsync(
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["order_no"] = new(FieldPermissionLevel.Hidden),
                ["customer_id"] = new(FieldPermissionLevel.WriteOnly),
                ["total_amount"] = new(FieldPermissionLevel.Masked, "full"),
                ["order_date"] = new(FieldPermissionLevel.Read),
                ["business_status"] = new(FieldPermissionLevel.Edit)
            });

        using (var first = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            Assert.Equal(200, (int)first.StatusCode);
            var json = await ReadJsonAsync(first);
            AssertProjectedData(json.GetProperty("output").GetProperty("data"));
            AssertProjectedData(json.GetProperty("events")[0].GetProperty("payload").GetProperty("data"));
        }

        await SaveOperatorPolicyAsync(
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["order_no"] = new(FieldPermissionLevel.Hidden),
                ["customer_id"] = new(FieldPermissionLevel.WriteOnly),
                ["total_amount"] = new(FieldPermissionLevel.Masked, "full"),
                ["order_date"] = new(FieldPermissionLevel.Read),
                ["business_status"] = new(FieldPermissionLevel.Read)
            });

        using (var replay = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var json = await ReadJsonAsync(replay);
            Assert.True(json.GetProperty("idempotency_replayed").GetBoolean());

            AssertProjectedData(json.GetProperty("output").GetProperty("data"));
            var payload = json.GetProperty("events")[0].GetProperty("payload");
            AssertProjectedData(payload.GetProperty("data"));
        }

        var persisted = Assert.Single(await Database.ListExecutionsAsync());
        using var persistedOutput = JsonDocument.Parse(persisted.OutputJson!);
        Assert.Equal("SO-001", persistedOutput.RootElement.GetProperty("data").GetProperty("order_no").GetString());
        var persistedEvent = Assert.Single(await Database.ListOutboxAsync());
        using var persistedPayload = JsonDocument.Parse(persistedEvent.PayloadJson);
        Assert.Equal("SO-001", persistedPayload.RootElement.GetProperty("data").GetProperty("order_no").GetString());
    }

    [PostgresFact]
    public async Task I08_Replay_TargetOwnershipChangesWhileAwaitingLock_RechecksLockedScope()
    {
        const string key = "rec-scope-i08-lock";
        var body = BuildExecuteBody(OrderId, key, expectedVersion: 1);
        using (var first = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            Assert.Equal(200, (int)first.StatusCode);
        }

        await SaveOperatorPolicyAsync(RecordScopeAst.CurrentDepartment());
        var otherDepartmentId = await Database.CreateDepartmentAsync("dept_record_scope_i08", "锁外部门");

        await using var connection = await Database.OpenConnectionAsync();
        await using var lockTransaction = await connection.BeginTransactionAsync();
        await using (var lockCommand = new NpgsqlCommand(
                   "SELECT id FROM business.business_record WHERE id = @id FOR UPDATE",
                   connection,
                   lockTransaction))
        {
            lockCommand.Parameters.AddWithValue("id", OrderId);
            Assert.Equal(OrderId, await lockCommand.ExecuteScalarAsync());
        }

        var replayTask = ExecuteOperationAsync(SubmitOperationId, body);
        await Task.Delay(250);

        await using (var updateCommand = new NpgsqlCommand(
                   """
                   UPDATE business.business_record
                   SET owner_department_id = @owner_department_id
                   WHERE id = @id
                   """,
                   connection,
                   lockTransaction))
        {
            updateCommand.Parameters.AddWithValue("owner_department_id", otherDepartmentId);
            updateCommand.Parameters.AddWithValue("id", OrderId);
            Assert.Equal(1, await updateCommand.ExecuteNonQueryAsync());
        }

        await lockTransaction.CommitAsync();
        using var replay = await replayTask;
        await AssertErrorAsync(replay, 403, "OPERATION_FORBIDDEN");

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(otherDepartmentId, record!.OwnerDepartmentId);
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
    }

    [PostgresFact]
    public async Task I09_FieldPolicyEditWithUsageWhitelistMissingWrite_ModifyingField_Returns403FieldForbidden()
    {
        await SaveOperatorPolicyAsync(
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["business_status"] = new(
                    FieldPermissionLevel.Edit,
                    null,
                    [AuthorizationContractConstants.FieldUsageRead, AuthorizationContractConstants.FieldUsageCompute])
            });

        using (var response = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, "rec-scope-i09-usage-deny", expectedVersion: 1)))
        {
            await AssertErrorAsync(response, 403, "OPERATION_FIELD_FORBIDDEN");
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I10_FieldPolicyEditWithWriteUsage_ModifyingField_Succeeds()
    {
        await SaveOperatorPolicyAsync(
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                // The submit operation's rule and invariant reference business_status, so compute
                // usage is also required after the P0 field authorization fix; this case still
                // proves the write usage whitelist allows the field write.
                ["business_status"] = new(
                    FieldPermissionLevel.Edit,
                    null,
                    [AuthorizationContractConstants.FieldUsageWrite, AuthorizationContractConstants.FieldUsageCompute])
            });

        using (var response = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, "rec-scope-i10-usage-allow", expectedVersion: 1)))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var json = await ReadJsonAsync(response);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.False(json.GetProperty("idempotency_replayed").GetBoolean());
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(record);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    private async Task SaveOperatorPolicyAsync(
        RecordScopeAst recordScope,
        IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies = null)
    {
        var policy = new EntityAccessPolicy(
            Id: Guid.NewGuid(),
            ApplicationId: ApplicationId,
            EntityCode: "sales_order",
            RoleCode: SalesOperatorRole,
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: recordScope,
            FieldPolicies: fieldPolicies ?? new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            Priority: 100,
            IsActive: true);
        await Database.Policies.SavePolicyAsync(policy);
    }

    private async Task UpdateRecordOwnershipAsync(
        Guid recordId,
        Guid? ownerDepartmentId = null,
        Guid? ownerUserId = null,
        Guid? createdBy = null)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            UPDATE business.business_record
            SET owner_department_id = COALESCE(@owner_department_id, owner_department_id),
                owner_user_id = COALESCE(@owner_user_id, owner_user_id),
                created_by = COALESCE(@created_by, created_by)
            WHERE id = @id
            """,
            connection);
        command.Parameters.AddWithValue("owner_department_id", (object?)ownerDepartmentId ?? DBNull.Value);
        command.Parameters.AddWithValue("owner_user_id", (object?)ownerUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("created_by", (object?)createdBy ?? DBNull.Value);
        command.Parameters.AddWithValue("id", recordId);
        var affected = await command.ExecuteNonQueryAsync();
        Assert.Equal(1, affected);
    }

    private static string ReadBusinessStatus(string dataJson)
    {
        using var document = JsonDocument.Parse(dataJson);
        return document.RootElement.GetProperty("business_status").GetString() ?? string.Empty;
    }

    private static void AssertProjectedData(JsonElement data)
    {
        Assert.False(data.TryGetProperty("order_no", out _));
        Assert.False(data.TryGetProperty("customer_id", out _));
        Assert.Equal(JsonValueKind.String, data.GetProperty("total_amount").ValueKind);
        Assert.All(data.GetProperty("total_amount").GetString()!, character => Assert.Equal('*', character));
        Assert.Equal("2026-12-28", data.GetProperty("order_date").GetString());
        Assert.Equal("submitted", data.GetProperty("business_status").GetString());
    }
}
