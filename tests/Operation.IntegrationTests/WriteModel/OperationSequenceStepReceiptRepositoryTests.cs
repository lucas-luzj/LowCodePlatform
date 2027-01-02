using System.Text.Json;
using LowCodePlatform.Infrastructure;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Infrastructure.Persistence;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.WriteModel;

public sealed class OperationSequenceStepReceiptRepositoryTests : OperationApiTestBase
{
    [PostgresFact]
    public async Task ReceiptEnsureAndCasUpdate_AreDurableAndPinnedToExactChildOperation()
    {
        var parentExecutionId = Guid.NewGuid();
        var childExecutionId = Guid.NewGuid();
        await InsertExecutionAsync(parentExecutionId, "business_action_sequence", 1);
        await InsertExecutionAsync(childExecutionId, "create_order", 3);

        var repository = CreateRepository();
        var request = new OperationSequenceStepReceiptCreateRequest(
            Guid.NewGuid(),
            ApplicationId,
            parentExecutionId,
            "create_order",
            0,
            "create_order",
            3,
            "sequence-child-key-001",
            new string('a', 64),
            "cancel_order",
            1,
            "sequence-compensation-key-001");

        var pending = await repository.EnsurePendingAsync(request);
        Assert.Equal("Pending", pending.Status);
        Assert.Equal(0L, pending.Revision);
        Assert.Equal("create_order", pending.OperationId);
        Assert.Equal(3, pending.OperationVersion);

        var repeated = await repository.EnsurePendingAsync(request);
        Assert.Equal(pending.Id, repeated.Id);
        Assert.Equal("Pending", repeated.Status);

        var started = await repository.TryUpdateAsync(
            pending.Id,
            expectedRevision: 0,
            new OperationSequenceStepReceiptUpdate(
                "Running", null, null, null, null, null, null, null, null,
                DateTimeOffset.UtcNow, null, null, null));
        Assert.True(started);

        using var outputDocument = JsonDocument.Parse("""{"record_id":"11111111-1111-4111-8111-111111111111"}""");
        var completed = await repository.TryUpdateAsync(
            pending.Id,
            expectedRevision: 1,
            new OperationSequenceStepReceiptUpdate(
                "Succeeded", childExecutionId, outputDocument.RootElement.Clone(), null, null, null, null, null, null,
                null, DateTimeOffset.UtcNow, null, null));
        Assert.True(completed);

        var staleUpdate = await repository.TryUpdateAsync(
            pending.Id,
            expectedRevision: 1,
            new OperationSequenceStepReceiptUpdate(
                "Failed", null, null, "SHOULD_NOT_APPLY", "stale", null, null, null, null,
                null, DateTimeOffset.UtcNow, null, null));
        Assert.False(staleUpdate);

        var invalidTransition = await repository.TryUpdateAsync(
            pending.Id,
            expectedRevision: 2,
            new OperationSequenceStepReceiptUpdate(
                "Running", childExecutionId, outputDocument.RootElement.Clone(), null, null, null, null, null, null,
                null, null, null, null));
        Assert.False(invalidTransition);

        var compensationExecutionId = Guid.NewGuid();
        await InsertExecutionAsync(compensationExecutionId, "cancel_order", 1);
        var compensationStarted = await repository.TryUpdateAsync(
            pending.Id,
            expectedRevision: 2,
            new OperationSequenceStepReceiptUpdate(
                "Succeeded", childExecutionId, outputDocument.RootElement.Clone(), null, null, "Running", null, null, null,
                null, null, DateTimeOffset.UtcNow, null));
        Assert.True(compensationStarted);

        var compensationCompleted = await repository.TryUpdateAsync(
            pending.Id,
            expectedRevision: 3,
            new OperationSequenceStepReceiptUpdate(
                "Succeeded", childExecutionId, outputDocument.RootElement.Clone(), null, null, "Compensated", compensationExecutionId, null, null,
                null, null, null, DateTimeOffset.UtcNow));
        Assert.True(compensationCompleted);

        var receipt = await repository.GetAsync(parentExecutionId, "create_order");
        Assert.NotNull(receipt);
        Assert.Equal("Succeeded", receipt!.Status);
        Assert.Equal(childExecutionId, receipt.ChildExecutionId);
        Assert.Equal(4L, receipt.Revision);
        Assert.Equal("Compensated", receipt.CompensationStatus);
        Assert.Equal(compensationExecutionId, receipt.CompensationExecutionId);
        Assert.Equal("cancel_order", receipt.CompensationOperationId);
        Assert.Equal(1, receipt.CompensationOperationVersion);

        var rows = await repository.ListByParentAsync(parentExecutionId);
        Assert.Single(rows);
        Assert.Equal(receipt.Id, rows[0].Id);
    }

    private PostgresOperationSequenceStepReceiptRepository CreateRepository()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSQL"] = Database.ConnectionString,
                ["Database:ConnectionStringEnvVar"] = "LOWCODE_SEQUENCE_RECEIPT_TEST_UNUSED_ENV_VAR"
            })
            .Build();
        return new PostgresOperationSequenceStepReceiptRepository(new PostgresConnectionFactory(configuration));
    }

    private async Task InsertExecutionAsync(Guid executionId, string operationId, int version)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO operation.execution (
                id, application_id, operation_id, operation_version, principal_id,
                input_hash, status, correlation_id)
            VALUES (
                @id, @application_id, @operation_id, @operation_version, @principal_id,
                @input_hash, 'Succeeded', @correlation_id)
            """,
            connection);
        command.Parameters.AddWithValue("id", executionId);
        command.Parameters.AddWithValue("application_id", ApplicationId);
        command.Parameters.AddWithValue("operation_id", operationId);
        command.Parameters.AddWithValue("operation_version", version);
        command.Parameters.AddWithValue("principal_id", OperatorId);
        command.Parameters.AddWithValue("input_hash", new string('b', 64));
        command.Parameters.AddWithValue("correlation_id", "sequence-receipt-test");
        await command.ExecuteNonQueryAsync();
    }
}
