using System.Text.Json;
using LowCodePlatform.Authorization.Infrastructure.Security;
using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Security;

public sealed class IdempotencySecurityTests : OperationApiTestBase
{
    private const string OperatorBApiKey = "sk-operation-operator-b-key";

    [PostgresFact]
    public async Task I01_DeniedPrincipal_WithExistingIdempotencyKey_Returns403WithoutReplayOrWrites()
    {
        const string key = "sec-denied-replay-key";
        var body = BuildExecuteBody(OrderId, key, expectedVersion: 1);

        using (var first = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            Assert.Equal(200, (int)first.StatusCode);
            var json = await ReadJsonAsync(first);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.False(json.GetProperty("idempotency_replayed").GetBoolean());
        }

        using (var denied = await ExecuteOperationAsync(SubmitOperationId, body, DeniedApiKey))
        {
            await AssertErrorAsync(denied, 403, "OPERATION_FORBIDDEN");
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
    public async Task I02_DifferentPrincipal_SameIdempotencyKey_DoesNotObtainOtherPrincipalsResult()
    {
        const string key = "sec-shared-key";
        var principalB = await CreateOperatorAsync("sales.operator.b", OperatorBApiKey);
        var orderB = await CreateOrderAsync("SO-B-001", "draft");

        Guid executionA;
        using (var first = await ExecuteOperationAsync(SubmitOperationId, BuildExecuteBody(OrderId, key)))
        {
            Assert.Equal(200, (int)first.StatusCode);
            var json = await ReadJsonAsync(first);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.False(json.GetProperty("idempotency_replayed").GetBoolean());
            executionA = json.GetProperty("execution_id").GetGuid();
        }

        using (var second = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(orderB, key),
                   OperatorBApiKey))
        {
            Assert.Equal(200, (int)second.StatusCode);
            var json = await ReadJsonAsync(second);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.False(json.GetProperty("idempotency_replayed").GetBoolean());
            Assert.NotEqual(executionA, json.GetProperty("execution_id").GetGuid());
            var output = json.GetProperty("output");
            Assert.Equal(orderB, output.GetProperty("record_id").GetGuid());
            Assert.Equal(2, output.GetProperty("version").GetInt32());
        }

        var recordA = await Database.GetRecordStateAsync(OrderId);
        var recordB = await Database.GetRecordStateAsync(orderB);
        Assert.Equal(2, recordA!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(recordA.DataJson));
        Assert.Equal(2, recordB!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(recordB.DataJson));
        Assert.Equal(2, await Database.CountExecutionAsync());
        Assert.Equal(2, await Database.CountIdempotencyAsync());

        var rows = await ListIdempotencyRowsAsync(key);
        Assert.Equal(2, rows.Count);
        var rowA = Assert.Single(rows, row => row.PrincipalId == OperatorId && row.TargetRecordId == OrderId);
        var rowB = Assert.Single(rows, row => row.PrincipalId == principalB && row.TargetRecordId == orderB);
        Assert.Equal(executionA, rowA.ExecutionId);
        Assert.NotEqual(executionA, rowB.ExecutionId);
    }

    [PostgresFact]
    public async Task I03_SamePrincipal_DifferentTargetRecordId_Returns409ConflictWithoutSecondSideEffect()
    {
        const string key = "sec-target-conflict-key";
        var otherOrderId = await CreateOrderAsync("SO-TARGET-002", "draft");

        using (var first = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, key, expectedVersion: 1)))
        {
            Assert.Equal(200, (int)first.StatusCode);
            Assert.Equal("Succeeded", (await ReadJsonAsync(first)).GetProperty("status").GetString());
        }

        using (var conflict = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(otherOrderId, key, expectedVersion: 1)))
        {
            await AssertErrorAsync(conflict, 409, "OPERATION_IDEMPOTENCY_CONFLICT");
        }

        var firstRecord = await Database.GetRecordStateAsync(OrderId);
        var otherRecord = await Database.GetRecordStateAsync(otherOrderId);
        Assert.Equal(2, firstRecord!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(firstRecord.DataJson));
        Assert.Equal(1, otherRecord!.Version);
        Assert.Equal("draft", ReadBusinessStatus(otherRecord.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I04_SamePrincipal_DifferentActiveDepartment_Returns409ConflictWithoutReplay()
    {
        const string key = "sec-department-conflict-key";
        var otherDepartmentId = await Database.CreateDepartmentAsync("dept_sales_other", "销售二部");
        await Database.UpsertMembershipAsync(OperatorId, otherDepartmentId, isPrimary: false);

        using (var first = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, key, expectedVersion: 1)))
        {
            Assert.Equal(200, (int)first.StatusCode);
            Assert.Equal("Succeeded", (await ReadJsonAsync(first)).GetProperty("status").GetString());
        }

        using (var conflict = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, key, expectedVersion: 1),
                   OperatorApiKey,
                   request => request.Headers.Add("X-Active-Department-Id", otherDepartmentId.ToString("D"))))
        {
            await AssertErrorAsync(conflict, 409, "OPERATION_IDEMPOTENCY_CONFLICT");
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I05_SamePrincipal_DifferentExpectedVersion_Returns409Conflict()
    {
        const string key = "sec-version-conflict-key";

        using (var first = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, key, expectedVersion: 1)))
        {
            Assert.Equal(200, (int)first.StatusCode);
            Assert.Equal("Succeeded", (await ReadJsonAsync(first)).GetProperty("status").GetString());
        }

        using (var conflict = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, key, expectedVersion: 2)))
        {
            await AssertErrorAsync(conflict, 409, "OPERATION_IDEMPOTENCY_CONFLICT");
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I06_SamePrincipal_IdenticalRequest_ReplaysWithSingleBusinessEffect()
    {
        const string key = "sec-replay-key";
        var body = BuildExecuteBody(OrderId, key, expectedVersion: 1);

        Guid executionId;
        Guid auditId;
        using (var first = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            Assert.Equal(200, (int)first.StatusCode);
            var json = await ReadJsonAsync(first);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.False(json.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(2, json.GetProperty("output").GetProperty("version").GetInt32());
            executionId = json.GetProperty("execution_id").GetGuid();
            auditId = json.GetProperty("audit_id").GetGuid();
        }

        using (var second = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            Assert.Equal(200, (int)second.StatusCode);
            var json = await ReadJsonAsync(second);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.True(json.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, json.GetProperty("execution_id").GetGuid());
            Assert.Equal(auditId, json.GetProperty("audit_id").GetGuid());
            Assert.Equal(2, json.GetProperty("output").GetProperty("version").GetInt32());
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());

        var row = Assert.Single(await ListIdempotencyRowsAsync(key));
        Assert.Equal(OperatorId, row.PrincipalId);
        Assert.Equal(DepartmentId, row.ActiveDepartmentId);
        Assert.Equal(OrderId, row.TargetRecordId);
        Assert.Equal<long?>(1L, row.ExpectedVersion);
        Assert.Equal(64, row.RequestFingerprint.Length);
        Assert.DoesNotContain("legacy:", row.RequestFingerprint, StringComparison.Ordinal);

        var expectedFingerprint = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId,
            SubmitOperationId,
            1,
            OperatorId,
            DepartmentId,
            OrderId,
            1,
            ParseJson("""{ "confirm": true }"""));
        Assert.Equal(expectedFingerprint, row.RequestFingerprint);
    }

    [PostgresFact]
    public async Task I07_ConcurrentSameKeySamePrincipal_OnlyOneBusinessEffect()
    {
        const string key = "sec-concurrent-key";
        var body = BuildExecuteBody(OrderId, key, inputJson: """{ "confirm": true }""");

        var tasks = Enumerable.Range(0, 20)
            .Select(_ => ExecuteOperationAsync(SubmitOperationId, body))
            .ToArray();
        var responses = await Task.WhenAll(tasks);

        var executionIds = new HashSet<Guid>();
        var nonReplayed = 0;
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.Equal(200, (int)response.StatusCode);
                var json = await ReadJsonAsync(response);
                var status = json.GetProperty("status").GetString();
                Assert.Contains(status, new[] { "Succeeded", "InProgress" });
                if (status == "Succeeded")
                {
                    executionIds.Add(json.GetProperty("execution_id").GetGuid());
                }

                if (!json.GetProperty("idempotency_replayed").GetBoolean())
                {
                    nonReplayed++;
                }
            }
        }

        Assert.Single(executionIds);
        Assert.Equal(1, nonReplayed);

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(2, record!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal("Completed", Assert.Single(await Database.ListIdempotencyStatusesAsync()));
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I08_LegacyFingerprintRow_Returns409ConflictWithoutReplay()
    {
        const string key = "sec-legacy-key";
        var input = ParseJson("""{ "confirm": true }""");
        var inputHash = OperationInputHasher.ComputeSha256Hex(input);
        var legacyExecutionId = Guid.NewGuid();
        var legacyIdempotencyId = Guid.NewGuid();

        await ExecuteSqlAsync(
            """
            INSERT INTO operation.execution
                (id, application_id, operation_id, operation_version, principal_id, active_department_id,
                 target_entity_id, target_record_id, idempotency_key, input_hash, status, correlation_id,
                 started_at, completed_at, rule_versions)
            VALUES
                (@id, @application_id, @operation_id, @operation_version, @principal_id, @active_department_id,
                 'sales_order', @target_record_id, @idempotency_key, @input_hash, 'Succeeded', 'legacy-correlation',
                 now(), now(), '[]'::jsonb)
            """,
            ("id", legacyExecutionId),
            ("application_id", ApplicationId),
            ("operation_id", SubmitOperationId),
            ("operation_version", 1),
            ("principal_id", OperatorId),
            ("active_department_id", DepartmentId),
            ("target_record_id", OrderId),
            ("idempotency_key", key),
            ("input_hash", inputHash));

        await ExecuteSqlAsync(
            """
            INSERT INTO operation.idempotency_record
                (id, application_id, operation_id, operation_version, principal_id, idempotency_key,
                 input_hash, active_department_id, target_record_id, expected_version, request_fingerprint,
                 status, execution_id, created_at, updated_at)
            VALUES
                (@id, @application_id, @operation_id, @operation_version, @principal_id, @idempotency_key,
                 @input_hash, @active_department_id, @target_record_id, 1, @request_fingerprint,
                 'Completed', @execution_id, now(), now())
            """,
            ("id", legacyIdempotencyId),
            ("application_id", ApplicationId),
            ("operation_id", SubmitOperationId),
            ("operation_version", 1),
            ("principal_id", OperatorId),
            ("idempotency_key", key),
            ("input_hash", inputHash),
            ("active_department_id", DepartmentId),
            ("target_record_id", OrderId),
            ("request_fingerprint", "legacy:" + inputHash),
            ("execution_id", legacyExecutionId));

        using (var conflict = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, key, expectedVersion: 1)))
        {
            await AssertErrorAsync(conflict, 409, "OPERATION_IDEMPOTENCY_CONFLICT");
        }

        var record = await Database.GetRecordStateAsync(OrderId);
        Assert.Equal(1, record!.Version);
        Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I09_ReplayAfterTargetSoftDelete_Returns404WithoutReturningHistoricalOutput()
    {
        const string key = "sec-soft-deleted-replay";
        var body = BuildExecuteBody(OrderId, key, expectedVersion: 1);

        using (var first = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            Assert.Equal(200, (int)first.StatusCode);
        }

        await ExecuteSqlAsync(
            """
            UPDATE business.business_record
            SET deleted_at = now(), deleted_by = @operator_id
            WHERE id = @id
            """,
            ("operator_id", OperatorId),
            ("id", OrderId));

        using (var replay = await ExecuteOperationAsync(SubmitOperationId, body))
        {
            var error = await AssertErrorAsync(replay, 404, "OPERATION_TARGET_NOT_FOUND");
            Assert.False(error.TryGetProperty("output", out _));
        }

        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task I10_ReplayWithoutTargetRecordId_Returns404WithoutReturningHistoricalOutput()
    {
        const string key = "sec-missing-target-replay";
        using (var first = await ExecuteOperationAsync(
                   SubmitOperationId,
                   BuildExecuteBody(OrderId, key, expectedVersion: 1)))
        {
            Assert.Equal(200, (int)first.StatusCode);
        }

        var fingerprint = OperationInputHasher.ComputeRequestFingerprint(
            ApplicationId,
            SubmitOperationId,
            1,
            OperatorId,
            DepartmentId,
            targetRecordId: null,
            expectedVersion: 1,
            ParseJson("""{ "confirm": true }"""));
        await ExecuteSqlAsync(
            """
            UPDATE operation.idempotency_record
            SET target_record_id = NULL, request_fingerprint = @fingerprint
            WHERE idempotency_key = @idempotency_key
            """,
            ("fingerprint", fingerprint),
            ("idempotency_key", key));

        using (var replay = await ExecuteOperationAsync(
                   SubmitOperationId,
                   """
                   {
                     "input": { "confirm": true },
                     "idempotency_key": "sec-missing-target-replay",
                     "expected_version": 1
                   }
                   """))
        {
            var error = await AssertErrorAsync(replay, 404, "OPERATION_TARGET_NOT_FOUND");
            Assert.False(error.TryGetProperty("output", out _));
        }

        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
    }

    private async Task<Guid> CreateOperatorAsync(string username, string apiKey)
    {
        var id = await Database.CreatePrincipalAsync(
            username,
            ApiKeyHasher.ComputeSha256Hex(apiKey),
            isActive: true,
            departmentId: DepartmentId,
            displayName: username);
        await Database.AssignRoleAsync(id, SalesOperatorRole);
        await Database.UpsertMembershipAsync(id, DepartmentId, isPrimary: true);
        return id;
    }

    private async Task<IReadOnlyList<IdempotencyRow>> ListIdempotencyRowsAsync(string idempotencyKey)
    {
        var rows = new List<IdempotencyRow>();
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT principal_id, active_department_id, target_record_id, expected_version,
                   request_fingerprint, input_hash, status, execution_id
            FROM operation.idempotency_record
            WHERE idempotency_key = @idempotency_key
            ORDER BY created_at ASC, id ASC
            """,
            connection);
        command.Parameters.AddWithValue("idempotency_key", idempotencyKey);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new IdempotencyRow(
                reader.GetGuid(0),
                reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.IsDBNull(2) ? null : reader.GetGuid(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetGuid(7)));
        }

        return rows;
    }

    private async Task ExecuteSqlAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static string ReadBusinessStatus(string dataJson)
    {
        using var document = JsonDocument.Parse(dataJson);
        return document.RootElement.GetProperty("business_status").GetString() ?? string.Empty;
    }

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private sealed record IdempotencyRow(
        Guid PrincipalId,
        Guid? ActiveDepartmentId,
        Guid? TargetRecordId,
        long? ExpectedVersion,
        string RequestFingerprint,
        string InputHash,
        string Status,
        Guid ExecutionId);
}
