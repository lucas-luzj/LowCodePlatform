using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.Application.Validation;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;
using LowCodePlatform.Operation.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Services;

public sealed class OperationSequenceExecutionServiceTests
{
    private static readonly Guid ApplicationId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    private static readonly Guid ParentExecutionId = Guid.Parse("cccccccc-cccc-4ccc-8ccc-cccccccccccc");

    [Fact]
    public async Task ExecuteAsync_ExecutesPinnedChildAndPersistsProjectedReceipt()
    {
        var repository = new FakeDefinitionRepository(CreateChildRecord());
        var receipts = new FakeReceiptRepository();
        var runtime = new FakeOperationRuntime();
        var service = CreateService(runtime, receipts, repository);
        var parent = ParentDefinition();
        var execution = ParentExecution();

        var result = await service.ExecuteAsync(
            "crm",
            parent,
            execution,
            Parse("""{}"""),
            Principal(),
            "sequence-test");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Output);
        Assert.Equal(1, runtime.Commands.Count);
        var childRequest = Assert.Single(runtime.Commands).OperationRequest;
        Assert.Equal("archive_customer", childRequest.OperationId);
        Assert.Equal(2, childRequest.OperationVersion);
        Assert.StartsWith("seq:", childRequest.IdempotencyKey);
        var receipt = Assert.Single(await receipts.ListByParentAsync(ParentExecutionId));
        Assert.Equal("Succeeded", receipt.Status);
        Assert.Equal(runtime.ResultExecutionId, receipt.ChildExecutionId);
        Assert.NotNull(receipt.ProjectedOutput);
    }

    [Fact]
    public async Task ExecuteAsync_RedeliveryResumesFromSucceededReceiptWithoutRepeatingChild()
    {
        var repository = new FakeDefinitionRepository(CreateChildRecord());
        var receipts = new FakeReceiptRepository();
        var runtime = new FakeOperationRuntime();
        var service = CreateService(runtime, receipts, repository);
        var parent = ParentDefinition();
        var execution = ParentExecution();
        var input = Parse("""{}""");

        var first = await service.ExecuteAsync("crm", parent, execution, input, Principal(), "sequence-test");
        var second = await service.ExecuteAsync("crm", parent, execution, input, Principal(), "sequence-test");

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        Assert.Single(runtime.Commands);
    }

    [Fact]
    public async Task ExecuteAsync_StopsAfterFirstFailedChildAndPersistsFailedReceipt()
    {
        var repository = new FakeDefinitionRepository(CreateChildRecord());
        var receipts = new FakeReceiptRepository();
        var runtime = new FakeOperationRuntime
        {
            ResultStatus = OperationContractConstants.ExecutionStatusFailed,
            ResultError = new OperationExecutionError { Code = "CHILD_REJECTED", Message = "rejected" }
        };
        var service = CreateService(runtime, receipts, repository);

        var result = await service.ExecuteAsync(
            "crm",
            ParentDefinition(),
            ParentExecution(),
            Parse("""{}"""),
            Principal(),
            "sequence-test");

        Assert.False(result.Succeeded);
        Assert.Equal("CHILD_REJECTED", result.ErrorCode);
        var receipt = Assert.Single(await receipts.ListByParentAsync(ParentExecutionId));
        Assert.Equal("Failed", receipt.Status);
        Assert.Equal("CHILD_REJECTED", receipt.ErrorCode);
    }

    private static OperationSequenceExecutionService CreateService(
        FakeOperationRuntime runtime,
        FakeReceiptRepository receipts,
        FakeDefinitionRepository definitions) =>
        new(
            runtime,
            receipts,
            new OperationSequenceDefinitionResolver(definitions),
            OperationDefinitionValidator.CreateDefault(),
            TimeProvider.System);

    private static OperationDefinition ParentDefinition()
    {
        using var schema = JsonDocument.Parse("""{"type":"object","additionalProperties":false}""");
        return new OperationDefinition
        {
            OperationId = "submit_order",
            Version = 7,
            OperationKind = OperationContractConstants.OperationKindBusinessAction,
            Target = new OperationTarget { EntityId = "customer" },
            InputSchema = schema.RootElement.Clone(),
            OutputSchema = schema.RootElement.Clone(),
            BusinessAction = new OperationBusinessAction
            {
                ActionBinding = new OperationBusinessActionBinding
                {
                    Type = "operation_sequence",
                    Steps = [new OperationBusinessActionStep
                    {
                        StepId = "archive",
                        OperationId = "archive_customer",
                        Version = 2
                    }]
                },
                FailurePolicy = "fail"
            }
        };
    }

    private static OperationExecutionRecord ParentExecution() =>
        new(
            ParentExecutionId,
            ApplicationId,
            "submit_order",
            7,
            Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd"),
            null,
            "customer",
            null,
            "parent-idempotency",
            OperationInputHasher.ComputeSha256Hex(Parse("""{}""")),
            OperationContractConstants.ExecutionStatusAccepted,
            OperationContractConstants.BusinessActionAcceptedResultCode,
            null,
            null,
            "sequence-correlation",
            DateTimeOffset.UtcNow,
            null,
            Parse("""{}"""));

    private static PrincipalContext Principal() =>
        new(
            Guid.Parse("dddddddd-dddd-4ddd-8ddd-dddddddddddd"),
            "sequence-test",
            "Sequence Test",
            null,
            ["business_user"],
            []);

    private static OperationDefinitionRecord CreateChildRecord()
    {
        var node = JsonNode.Parse(SchemaTestHelper.ReadRepoText(
            "definitions/schemas/operation/samples/valid-archive-customer.json"))!.AsObject();
        node["operation_id"] = "archive_customer";
        node["version"] = 2;
        var document = JsonSerializer.Deserialize<OperationDefinitionDocument>(node.ToJsonString())!;
        return new OperationDefinitionRecord
        {
            Id = Guid.NewGuid(),
            DefinitionId = Guid.NewGuid(),
            ApplicationDbId = ApplicationId,
            OperationId = "archive_customer",
            Version = 2,
            Status = OperationContractConstants.LifecyclePublished,
            Document = document
        };
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private sealed class FakeDefinitionRepository(OperationDefinitionRecord record) : IOperationDefinitionRepository
    {
        public Task<OperationDefinitionRecord?> GetPublishedAsync(
            string applicationCode,
            string operationId,
            int? version,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<OperationDefinitionRecord?>(
                string.Equals(applicationCode, "crm", StringComparison.Ordinal)
                && string.Equals(operationId, record.OperationId, StringComparison.Ordinal)
                && version == record.Version
                    ? record
                    : null);

        public Task<OperationDefinitionRecord?> GetCurrentAsync(
            string applicationCode,
            string operationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<OperationDefinitionRecord?>(null);

        public Task<OperationDefinitionRecord> RegisterDraftAsync(
            string applicationCode,
            OperationDefinitionDocument document,
            Guid? createdBy,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OperationDefinitionRecord> PublishAsync(
            string applicationCode,
            string operationId,
            Guid? operatorId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeOperationRuntime : IOperationRuntime
    {
        public List<OperationExecuteCommand> Commands { get; } = [];
        public Guid ResultExecutionId { get; } = Guid.NewGuid();
        public string ResultStatus { get; init; } = OperationContractConstants.ExecutionStatusSucceeded;
        public OperationExecutionError? ResultError { get; init; }

        public Task<OperationExecutionResult> ExecuteAsync(
            OperationExecuteCommand command,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            return Task.FromResult(new OperationExecutionResult
            {
                ExecutionId = ResultExecutionId,
                Status = ResultStatus,
                OperationId = command.OperationRequest.OperationId,
                OperationVersion = command.OperationRequest.OperationVersion ?? 0,
                Output = Parse("""{}"""),
                Error = ResultError,
                CorrelationId = command.CorrelationId
            });
        }
    }

    private sealed class FakeReceiptRepository : IOperationSequenceStepReceiptRepository
    {
        private readonly Dictionary<(Guid ParentExecutionId, string StepId), OperationSequenceStepReceiptRecord> _records = [];

        public Task<OperationSequenceStepReceiptRecord> EnsurePendingAsync(
            OperationSequenceStepReceiptCreateRequest request,
            CancellationToken cancellationToken = default)
        {
            var key = (request.ParentExecutionId, request.StepId);
            if (_records.TryGetValue(key, out var existing))
            {
                if (!string.Equals(existing.InputHash, request.InputHash, StringComparison.Ordinal)
                    || !string.Equals(existing.ChildIdempotencyKey, request.ChildIdempotencyKey, StringComparison.Ordinal))
                    throw new InvalidOperationException("Receipt identity conflict.");
                return Task.FromResult(existing);
            }

            var now = DateTimeOffset.UtcNow;
            var receipt = new OperationSequenceStepReceiptRecord(
                request.Id,
                request.ApplicationId,
                request.ParentExecutionId,
                request.StepId,
                request.StepOrder,
                request.OperationId,
                request.OperationVersion,
                "Pending",
                request.ChildIdempotencyKey,
                null,
                request.InputHash,
                null,
                null,
                null,
                request.CompensationOperationId,
                request.CompensationOperationVersion,
                request.CompensationIdempotencyKey,
                null,
                null,
                null,
                null,
                null,
                null,
                1,
                now,
                now);
            _records.Add(key, receipt);
            return Task.FromResult(receipt);
        }

        public Task<OperationSequenceStepReceiptRecord?> GetAsync(
            Guid parentExecutionId,
            string stepId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_records.GetValueOrDefault((parentExecutionId, stepId)));

        public Task<IReadOnlyList<OperationSequenceStepReceiptRecord>> ListByParentAsync(
            Guid parentExecutionId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OperationSequenceStepReceiptRecord>>(
                _records.Values.Where(record => record.ParentExecutionId == parentExecutionId)
                    .OrderBy(record => record.StepOrder)
                    .ToArray());

        public Task<bool> TryUpdateAsync(
            Guid receiptId,
            long expectedRevision,
            OperationSequenceStepReceiptUpdate update,
            CancellationToken cancellationToken = default)
        {
            var entry = _records.FirstOrDefault(pair => pair.Value.Id == receiptId);
            if (entry.Value is null || entry.Value.Revision != expectedRevision)
                return Task.FromResult(false);

            var current = entry.Value;
            _records[entry.Key] = current with
            {
                Status = update.Status,
                ChildExecutionId = update.ChildExecutionId,
                ProjectedOutput = update.ProjectedOutput,
                ErrorCode = update.ErrorCode,
                ErrorMessage = update.ErrorMessage,
                CompensationStatus = update.CompensationStatus,
                CompensationExecutionId = update.CompensationExecutionId,
                CompensationErrorCode = update.CompensationErrorCode,
                CompensationErrorMessage = update.CompensationErrorMessage,
                StartedAt = update.StartedAt,
                CompletedAt = update.CompletedAt,
                CompensationStartedAt = update.CompensationStartedAt,
                CompensationCompletedAt = update.CompensationCompletedAt,
                Revision = current.Revision + 1,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            return Task.FromResult(true);
        }
    }
}
