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
    public async Task ExecuteAsync_RejectsParentDefinitionIdentityMismatch()
    {
        var repository = new FakeDefinitionRepository(CreateChildRecord());
        var receipts = new FakeReceiptRepository();
        var runtime = new FakeOperationRuntime();
        var service = CreateService(runtime, receipts, repository);

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            service.ExecuteAsync(
                "crm",
                ParentDefinition() with { Version = 8 },
                ParentExecution(),
                Parse("""{}"""),
                Principal(),
                "sequence-test"));

        Assert.Empty(runtime.Commands);
        Assert.Empty(await receipts.ListByParentAsync(ParentExecutionId));
    }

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
        Assert.Single(runtime.Commands);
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
    public async Task ExecuteAsync_RejectPolicyRejectsStepOutputDependenciesBeforeStarting()
    {
        var repository = new FakeDefinitionRepository(
            CreateChildRecord("archive_first", 2),
            CreateChildRecord("archive_second", 3));
        var receipts = new FakeReceiptRepository();
        var runtime = new FakeOperationRuntime();
        var first = new OperationBusinessActionStep
        {
            StepId = "first",
            OperationId = "archive_first",
            Version = 2,
            OutputProjection =
            [
                new OperationSequenceOutputProjection { OutputKey = "id", SourcePointer = "/id" }
            ]
        };
        var second = new OperationBusinessActionStep
        {
            StepId = "second",
            OperationId = "archive_second",
            Version = 3,
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/customer_id",
                    Source = new OperationSequenceValueSource
                    {
                        Kind = "step_output_ref",
                        StepId = "first",
                        Pointer = "/id"
                    }
                }
            ]
        };
        var service = CreateService(runtime, receipts, repository);

        var result = await service.ExecuteAsync(
            "crm",
            ParentDefinition([first, second], "reject"),
            ParentExecution(),
            Parse("""{}"""),
            Principal(),
            "sequence-test");

        Assert.False(result.Succeeded);
        Assert.Equal("OPERATION_SEQUENCE_REJECT_REQUIRES_PARENT_ONLY_MAPPINGS", result.ErrorCode);
        Assert.Empty(runtime.Commands);
        Assert.Empty(await receipts.ListByParentAsync(ParentExecutionId));
    }

    [Fact]
    public async Task ExecuteAsync_LeavesReceiptRunningWhenConcurrentChildDeliveryIsInProgress()
    {
        var repository = new FakeDefinitionRepository(CreateChildRecord());
        var receipts = new FakeReceiptRepository();
        FakeOperationRuntime runtime = null!;
        runtime = new FakeOperationRuntime
        {
            StatusSelector = _ => runtime.Commands.Count == 1
                ? OperationContractConstants.ExecutionStatusInProgress
                : OperationContractConstants.ExecutionStatusSucceeded
        };
        var service = CreateService(runtime, receipts, repository);
        var execution = ParentExecution();
        var input = Parse("""{}""");

        var first = await Assert.ThrowsAsync<OperationException>(() =>
            service.ExecuteAsync("crm", ParentDefinition(), execution, input, Principal(), "sequence-test"));
        Assert.Equal(OperationErrorCodes.OutcomeUnknown, first.Code);
        var running = Assert.Single(await receipts.ListByParentAsync(ParentExecutionId));
        Assert.Equal("Running", running.Status);

        var second = await service.ExecuteAsync(
            "crm", ParentDefinition(), execution, input, Principal(), "sequence-test");

        Assert.True(second.Succeeded);
        Assert.Equal(2, runtime.Commands.Count);
        var completed = Assert.Single(await receipts.ListByParentAsync(ParentExecutionId));
        Assert.Equal("Succeeded", completed.Status);
    }

    [Fact]
    public async Task ExecuteAsync_EnforcesDeadlineAfterLastChildReturns()
    {
        var startedAt = DateTimeOffset.UtcNow;
        var clock = new ManualTimeProvider(startedAt);
        var repository = new FakeDefinitionRepository(CreateChildRecord());
        var receipts = new FakeReceiptRepository();
        var runtime = new FakeOperationRuntime
        {
            StatusSelector = _ =>
            {
                clock.Advance(TimeSpan.FromMinutes(11));
                return OperationContractConstants.ExecutionStatusSucceeded;
            }
        };
        var service = CreateService(runtime, receipts, repository, clock);
        var parentExecution = ParentExecution() with { StartedAt = startedAt };

        var result = await service.ExecuteAsync(
            "crm",
            ParentDefinition(),
            parentExecution,
            Parse("""{}"""),
            Principal(),
            "sequence-test");

        Assert.False(result.Succeeded);
        Assert.Equal("OPERATION_SEQUENCE_TIMEOUT", result.ErrorCode);
        var receipt = Assert.Single(await receipts.ListByParentAsync(ParentExecutionId));
        Assert.Equal("Succeeded", receipt.Status);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotFailRunningReceiptWhenRecoveryLookupIsUnavailable()
    {
        var startedAt = DateTimeOffset.UtcNow;
        var clock = new ManualTimeProvider(startedAt);
        var repository = new FakeDefinitionRepository(CreateChildRecord());
        var receipts = new FakeReceiptRepository();
        var runtime = new FakeOperationRuntime
        {
            ResultStatus = OperationContractConstants.ExecutionStatusInProgress
        };
        var service = CreateService(runtime, receipts, repository, clock);
        var execution = ParentExecution() with { StartedAt = startedAt };

        var firstAttempt = await Assert.ThrowsAsync<OperationException>(() =>
            service.ExecuteAsync(
                "crm", ParentDefinition(), execution, Parse("""{}"""), Principal(), "sequence-test"));
        Assert.Equal(OperationErrorCodes.OutcomeUnknown, firstAttempt.Code);
        Assert.Equal("Running", Assert.Single(await receipts.ListByParentAsync(ParentExecutionId)).Status);

        clock.Advance(TimeSpan.FromMinutes(11));
        var recoveryAttempt = await Assert.ThrowsAsync<OperationException>(() =>
            service.ExecuteAsync(
                "crm", ParentDefinition(), execution, Parse("""{}"""), Principal(), "sequence-test"));

        Assert.Equal(OperationErrorCodes.OutcomeUnknown, recoveryAttempt.Code);
        Assert.Equal("Running", Assert.Single(await receipts.ListByParentAsync(ParentExecutionId)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_CompensatesSuccessfulStepsInReverseOrder()
    {
        var repository = new FakeDefinitionRepository(
            CreateChildRecord("archive_first", 2),
            CreateChildRecord("archive_second", 3),
            CreateChildRecord("fail_third", 4),
            CreateChildRecord("restore_first", 5),
            CreateChildRecord("restore_second", 6),
            CreateChildRecord("restore_third", 7));
        var receipts = new FakeReceiptRepository();
        var runtime = new FakeOperationRuntime
        {
            StatusSelector = command => string.Equals(
                command.OperationRequest.OperationId,
                "fail_third",
                StringComparison.Ordinal)
                    ? OperationContractConstants.ExecutionStatusFailed
                    : OperationContractConstants.ExecutionStatusSucceeded,
            ResultError = new OperationExecutionError { Code = "THIRD_STEP_FAILED", Message = "failed" }
        };
        var steps = new[]
        {
            StepWithCompensation("first", "archive_first", 2, "restore_first", 5),
            StepWithCompensation("second", "archive_second", 3, "restore_second", 6),
            StepWithCompensation("third", "fail_third", 4, "restore_third", 7)
        };
        var service = CreateService(runtime, receipts, repository);

        var result = await service.ExecuteAsync(
            "crm",
            ParentDefinition(steps, "compensate"),
            ParentExecution(),
            Parse("""{}"""),
            Principal(),
            "sequence-test");

        Assert.False(result.Succeeded);
        Assert.Equal(
            new[] { "archive_first", "archive_second", "fail_third", "restore_second", "restore_first" },
            runtime.Commands.Select(command => command.OperationRequest.OperationId));
        var stored = await receipts.ListByParentAsync(ParentExecutionId);
        Assert.Equal("Compensated", Assert.Single(stored, item => item.StepId == "first").CompensationStatus);
        Assert.Equal("Compensated", Assert.Single(stored, item => item.StepId == "second").CompensationStatus);
        Assert.Equal("Failed", Assert.Single(stored, item => item.StepId == "third").Status);
    }

    [Fact]
    public async Task ExecuteAsync_CompensatesWhenCommittedChildOutputCannotBeProjected()
    {
        var repository = new FakeDefinitionRepository(
            CreateChildRecord("archive_customer", 2),
            CreateChildRecord("restore_customer", 4));
        var receipts = new FakeReceiptRepository();
        var runtime = new FakeOperationRuntime
        {
            ResultOutput = Parse("""{"id":"created-customer-1"}""")
        };
        var step = StepWithCompensation("archive", "archive_customer", 2, "restore_customer", 4);
        step = step with
        {
            OutputProjection =
            [
                new OperationSequenceOutputProjection { OutputKey = "id", SourcePointer = "/id" },
                new OperationSequenceOutputProjection { OutputKey = "archived", SourcePointer = "/archived" }
            ],
            Compensation = step.Compensation! with
            {
                InputMapping =
                [
                    new OperationSequenceInputMapping
                    {
                        TargetPointer = "/customer_id",
                        Source = new OperationSequenceValueSource
                        {
                            Kind = "step_output_ref",
                            StepId = "archive",
                            Pointer = "/id"
                        }
                    }
                ]
            }
        };
        var service = CreateService(runtime, receipts, repository);

        var result = await service.ExecuteAsync(
            "crm",
            ParentDefinition(
                [step],
                "compensate",
                JsonNode.Parse("""{"type":"object","properties":{"id":{"type":"string"},"archived":{"type":"boolean"}},"additionalProperties":false}""")),
            ParentExecution(),
            Parse("""{}"""),
            Principal(),
            "sequence-test");

        Assert.False(result.Succeeded);
        Assert.Equal("OPERATION_SEQUENCE_OUTPUT_PROJECTION_FAILED", result.ErrorCode);
        Assert.Equal(new[] { "archive_customer", "restore_customer" },
            runtime.Commands.Select(command => command.OperationRequest.OperationId));
        var receipt = Assert.Single(await receipts.ListByParentAsync(ParentExecutionId));
        Assert.Equal("Succeeded", receipt.Status);
        Assert.Equal("OPERATION_SEQUENCE_OUTPUT_PROJECTION_FAILED", receipt.ErrorCode);
        Assert.Equal("Compensated", receipt.CompensationStatus);
        Assert.Equal("created-customer-1", receipt.ProjectedOutput!.Value.GetProperty("id").GetString());
        Assert.Equal(
            "created-customer-1",
            runtime.Commands[1].OperationRequest.Input!.Value.GetProperty("customer_id").GetString());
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
        FakeDefinitionRepository definitions,
        TimeProvider? timeProvider = null) =>
        new(
            runtime,
            receipts,
            new OperationSequenceDefinitionResolver(definitions),
            OperationDefinitionValidator.CreateDefault(),
            timeProvider ?? TimeProvider.System);

    private static OperationDefinition ParentDefinition(
        IReadOnlyList<OperationBusinessActionStep>? steps = null,
        string failurePolicy = "fail",
        JsonNode? outputSchemaOverride = null)
    {
        using var inputSchema = JsonDocument.Parse("""{"type":"object","additionalProperties":false}""");
        using var outputSchema = JsonDocument.Parse((outputSchemaOverride
            ?? JsonNode.Parse("""{"type":"object","properties":{"archived":{"type":"boolean"}},"additionalProperties":false}"""))!.ToJsonString());
        return new OperationDefinition
        {
            OperationId = "submit_order",
            Version = 7,
            OperationKind = OperationContractConstants.OperationKindBusinessAction,
            Target = new OperationTarget { EntityId = "customer" },
            InputSchema = inputSchema.RootElement.Clone(),
            OutputSchema = outputSchema.RootElement.Clone(),
            BusinessAction = new OperationBusinessAction
            {
                ActionBinding = new OperationBusinessActionBinding
                {
                    Type = "operation_sequence",
                    Steps = steps ?? [new OperationBusinessActionStep
                    {
                        StepId = "archive",
                        OperationId = "archive_customer",
                        Version = 2
                    }]
                },
                FailurePolicy = failurePolicy
            }
        };
    }

    private static OperationBusinessActionStep StepWithCompensation(
        string stepId,
        string operationId,
        int version,
        string compensationOperationId,
        int compensationVersion) =>
        new()
        {
            StepId = stepId,
            OperationId = operationId,
            Version = version,
            Compensation = new OperationSequenceCompensation
            {
                OperationId = compensationOperationId,
                Version = compensationVersion
            }
        };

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

    private static OperationDefinitionRecord CreateChildRecord(string operationId = "archive_customer", int version = 2)
    {
        var node = JsonNode.Parse(SchemaTestHelper.ReadRepoText(
            "definitions/schemas/operation/samples/valid-archive-customer.json"))!.AsObject();
        node["operation_id"] = operationId;
        node["version"] = version;
        node["input_schema"] = JsonNode.Parse("""{"type":"object","properties":{"customer_id":{"type":"string"}},"additionalProperties":false}""");
        node["output_schema"] = JsonNode.Parse("""{"type":"object","properties":{"archived":{"type":"boolean"},"id":{"type":"string"}},"required":["archived","id"],"additionalProperties":false}""");
        var document = JsonSerializer.Deserialize<OperationDefinitionDocument>(node.ToJsonString())!;
        return new OperationDefinitionRecord
        {
            Id = Guid.NewGuid(),
            DefinitionId = Guid.NewGuid(),
            ApplicationDbId = ApplicationId,
            OperationId = operationId,
            Version = version,
            Status = OperationContractConstants.LifecyclePublished,
            Document = document
        };
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private sealed class FakeDefinitionRepository : IOperationDefinitionRepository
    {
        private readonly IReadOnlyDictionary<(string OperationId, int Version), OperationDefinitionRecord> _records;

        public FakeDefinitionRepository(params OperationDefinitionRecord[] records) =>
            _records = records.ToDictionary(record => (record.OperationId, record.Version));

        public Task<OperationDefinitionRecord?> GetPublishedAsync(
            string applicationCode,
            string operationId,
            int? version,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<OperationDefinitionRecord?>(
                string.Equals(applicationCode, "crm", StringComparison.Ordinal)
                && version is { } pinned
                && _records.TryGetValue((operationId, pinned), out var record)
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

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan amount) => _now = _now.Add(amount);
    }

    private sealed class FakeOperationRuntime : IOperationRuntime
    {
        public List<OperationExecuteCommand> Commands { get; } = [];
        public Guid ResultExecutionId { get; } = Guid.NewGuid();
        public string ResultStatus { get; init; } = OperationContractConstants.ExecutionStatusSucceeded;
        public Func<OperationExecuteCommand, string>? StatusSelector { get; init; }
        public OperationExecutionError? ResultError { get; init; }
        public JsonElement ResultOutput { get; init; } = Parse("""{}""");

        public Task<OperationExecutionResult> ExecuteAsync(
            OperationExecuteCommand command,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command);
            return Task.FromResult(new OperationExecutionResult
            {
                ExecutionId = ResultExecutionId,
                Status = StatusSelector?.Invoke(command) ?? ResultStatus,
                OperationId = command.OperationRequest.OperationId,
                OperationVersion = command.OperationRequest.OperationVersion ?? 0,
                Output = ResultOutput,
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
