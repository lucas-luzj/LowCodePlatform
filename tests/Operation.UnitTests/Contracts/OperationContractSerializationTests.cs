using System.Text.Json;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Contracts;

public sealed class OperationContractSerializationTests
{
    [Fact]
    public void ContractRevision_And_StatusConstants_ShouldBeStable()
    {
        Assert.Equal("operation-contract/1.0.0", OperationContractConstants.ContractRevision);
        Assert.Equal("1.0.0", OperationContractConstants.SchemaVersion);
        Assert.Equal(new[] { "Succeeded", "Rejected", "Failed", "OutcomeUnknown", "InProgress", "Accepted" }, OperationContractConstants.ExecutionStatuses);
        Assert.Equal(new[] { "draft", "validated", "published", "deprecated" }, OperationContractConstants.DefinitionLifecycleStatuses);
        Assert.Contains("pre_condition", OperationContractConstants.RulePhases);
        Assert.Contains("decision", OperationContractConstants.RulePhases);
    }

    [Theory]
    [InlineData(OperationErrorCodes.NotFound, 404)]
    [InlineData(OperationErrorCodes.NotPublished, 409)]
    [InlineData(OperationErrorCodes.InputInvalid, 400)]
    [InlineData(OperationErrorCodes.Forbidden, 403)]
    [InlineData(OperationErrorCodes.FieldForbidden, 403)]
    [InlineData(OperationErrorCodes.PreconditionFailed, 409)]
    [InlineData(OperationErrorCodes.InvariantViolated, 422)]
    [InlineData(OperationErrorCodes.StateTransitionInvalid, 409)]
    [InlineData(OperationErrorCodes.ConcurrencyConflict, 409)]
    [InlineData(OperationErrorCodes.IdempotencyConflict, 409)]
    [InlineData(OperationErrorCodes.IdempotencyInProgress, 409)]
    [InlineData(OperationErrorCodes.RuleInvalid, 422)]
    [InlineData(OperationErrorCodes.RuleBudgetExceeded, 422)]
    [InlineData(OperationErrorCodes.AuditFailed, 500)]
    [InlineData(OperationErrorCodes.OutboxFailed, 500)]
    [InlineData(OperationErrorCodes.OutcomeUnknown, 500)]
    public void ErrorCodes_ShouldHaveStableHttpMapping(string code, int expectedStatus)
    {
        Assert.False(string.IsNullOrWhiteSpace(code));
        Assert.Equal(expectedStatus, OperationErrorCodes.GetDefaultHttpStatusCode(code));
    }

    [Fact]
    public void OperationException_ShouldCarryCodeStatusAndDiagnostics()
    {
        var diagnostics = new[]
        {
            new OperationDiagnostic(OperationErrorCodes.RuleInvalid, OperationDiagnosticSeverity.Error, "$.rules[0]", "bad rule")
        };
        var exception = new OperationException(OperationErrorCodes.RuleInvalid, "invalid rule", diagnostics: diagnostics);

        Assert.Equal("OPERATION_RULE_INVALID", exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
        Assert.Single(exception.Diagnostics);
        Assert.Equal("$.rules[0]", exception.Diagnostics[0].Path);
    }

    [Fact]
    public void OperationRequest_ShouldSerializeWithSnakeCaseNames_AndRoundTrip()
    {
        var request = new OperationRequest
        {
            OperationId = "submit_sales_order",
            OperationVersion = 1,
            Input = JsonSerializer.SerializeToElement(new { credit_limit = 1000m }),
            TargetRecordId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            IdempotencyKey = "order-001",
            ExpectedVersion = 3
        };

        var json = JsonSerializer.Serialize(request);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("submit_sales_order", root.GetProperty("operation_id").GetString());
        Assert.Equal(1, root.GetProperty("operation_version").GetInt32());
        Assert.Equal("order-001", root.GetProperty("idempotency_key").GetString());
        Assert.Equal(3, root.GetProperty("expected_version").GetInt32());
        Assert.True(root.TryGetProperty("target_record_id", out _));
        Assert.True(root.TryGetProperty("input", out _));

        var roundTrip = JsonSerializer.Deserialize<OperationRequest>(json)!;
        Assert.Equal(request.OperationId, roundTrip.OperationId);
        Assert.Equal(request.OperationVersion, roundTrip.OperationVersion);
        Assert.Equal(request.IdempotencyKey, roundTrip.IdempotencyKey);
        Assert.Equal(request.ExpectedVersion, roundTrip.ExpectedVersion);
        Assert.Equal(request.TargetRecordId, roundTrip.TargetRecordId);
    }

    [Fact]
    public void OperationExecutionResult_ShouldSerializeAndRoundTrip()
    {
        var executionId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var result = new OperationExecutionResult
        {
            ExecutionId = executionId,
            Status = OperationContractConstants.ExecutionStatusSucceeded,
            OperationId = "submit_sales_order",
            OperationVersion = 2,
            Output = JsonSerializer.SerializeToElement(new { business_status = "Submitted" }),
            Error = null,
            IdempotencyReplayed = true,
            CorrelationId = "corr-123",
            AuditId = Guid.Parse("33333333-3333-3333-3333-333333333333"),
            Events =
            [
                new OperationEmittedEvent
                {
                    EventType = "sales_order.submitted",
                    Payload = JsonSerializer.SerializeToElement(new { order_id = "o-1" })
                }
            ],
            CompletedAt = DateTimeOffset.Parse("2026-01-02T03:04:05+00:00")
        };

        var json = JsonSerializer.Serialize(result);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal(executionId.ToString(), root.GetProperty("execution_id").GetString());
        Assert.Equal("Succeeded", root.GetProperty("status").GetString());
        Assert.Equal("submit_sales_order", root.GetProperty("operation_id").GetString());
        Assert.Equal(2, root.GetProperty("operation_version").GetInt32());
        Assert.True(root.GetProperty("idempotency_replayed").GetBoolean());
        Assert.Equal("corr-123", root.GetProperty("correlation_id").GetString());
        Assert.True(root.TryGetProperty("audit_id", out _));
        Assert.True(root.TryGetProperty("events", out var events));
        Assert.Equal("sales_order.submitted", events[0].GetProperty("event_type").GetString());

        var roundTrip = JsonSerializer.Deserialize<OperationExecutionResult>(json)!;
        Assert.Equal(result.ExecutionId, roundTrip.ExecutionId);
        Assert.Equal(result.Status, roundTrip.Status);
        Assert.Equal(result.OperationVersion, roundTrip.OperationVersion);
        Assert.Equal(result.CorrelationId, roundTrip.CorrelationId);
        Assert.Equal(result.AuditId, roundTrip.AuditId);
        Assert.True(roundTrip.IdempotencyReplayed);
        Assert.Single(roundTrip.Events);
        Assert.Equal("sales_order.submitted", roundTrip.Events[0].EventType);
    }

    [Fact]
    public void OperationExecutionResult_Error_ShouldSerializeSnakeCase()
    {
        var result = new OperationExecutionResult
        {
            ExecutionId = Guid.NewGuid(),
            Status = OperationContractConstants.ExecutionStatusRejected,
            OperationId = "submit_sales_order",
            OperationVersion = 1,
            Error = new OperationExecutionError
            {
                Code = OperationErrorCodes.PreconditionFailed,
                Message = "status must be Draft",
                Details = JsonSerializer.SerializeToElement(new { field = "business_status" })
            },
            CorrelationId = "corr-err"
        };

        var json = JsonSerializer.Serialize(result);
        using var document = JsonDocument.Parse(json);
        var error = document.RootElement.GetProperty("error");

        Assert.Equal(OperationErrorCodes.PreconditionFailed, error.GetProperty("code").GetString());
        Assert.Equal("status must be Draft", error.GetProperty("message").GetString());
        Assert.Equal("business_status", error.GetProperty("details").GetProperty("field").GetString());
    }

    [Fact]
    public void OperationDefinitionDocument_ShouldDeserializeFromSample()
    {
        var json = SchemaTestHelper.ReadRepoText("definitions/schemas/operation/samples/valid-submit-sales-order.json");
        var document = JsonSerializer.Deserialize<OperationDefinitionDocument>(json)!;

        Assert.Equal("submit_sales_order", document.OperationId);
        Assert.Equal(1, document.Version);
        Assert.Equal("SalesOrder", document.Target!.EntityId);
        Assert.Equal("id", document.Target.IdField);
        Assert.Equal(2, document.Preconditions.Count);
        Assert.Equal("sales_order.submit", document.Authorization!.Action);
        Assert.Single(document.Invariants);
        Assert.Equal(2, document.Rules.Count);
        Assert.Equal("decision", document.Rules[0].Phase);
        Assert.Single(document.StateTransitions);
        Assert.Equal("single_transaction", document.TransactionPolicy!.Mode);
        Assert.Equal("version", document.ConcurrencyPolicy!.Mode);
        Assert.True(document.IdempotencyPolicy!.Required);
        Assert.Equal(86400, document.IdempotencyPolicy.RetentionSeconds);
        Assert.Single(document.Effects);
        Assert.Equal("set_field", document.Effects[0].Type);
        Assert.Single(document.DomainEvents);
        Assert.True(document.AuditPolicy!.Strong);
        Assert.Equal(2, document.AuditPolicy.SensitiveFields.Count);
        Assert.Equal("Rejected", document.FailurePolicy!.BusinessRejection);
        Assert.False(document.FailurePolicy.RetryOnUnknown);
        Assert.Equal("compensating_operation", document.CompensationPolicy!.Mode);
        Assert.Equal("reopen_sales_order", document.CompensationPolicy.CompensationOperationId);
    }

    [Fact]
    public void OperationDefinitionRecord_ShouldSerializeAndRoundTrip()
    {
        var record = new OperationDefinitionRecord
        {
            Id = Guid.Parse("44444444-4444-4444-4444-444444444444"),
            DefinitionId = Guid.Parse("55555555-5555-5555-5555-555555555555"),
            ApplicationDbId = Guid.Parse("66666666-6666-6666-6666-666666666666"),
            OperationId = "submit_sales_order",
            Version = 1,
            Status = OperationContractConstants.LifecyclePublished,
            SchemaVersion = OperationContractConstants.SchemaVersion,
            ContentHash = "sha256:abc",
            Document = new OperationDefinitionDocument { OperationId = "submit_sales_order", Version = 1, Name = "submit" },
            CreatedAt = DateTimeOffset.Parse("2026-01-01T00:00:00+00:00"),
            CreatedBy = Guid.Parse("77777777-7777-7777-7777-777777777777"),
            PublishedAt = DateTimeOffset.Parse("2026-01-02T00:00:00+00:00")
        };

        var json = JsonSerializer.Serialize(record);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("submit_sales_order", root.GetProperty("operation_id").GetString());
        Assert.Equal("published", root.GetProperty("status").GetString());
        Assert.Equal("sha256:abc", root.GetProperty("content_hash").GetString());
        Assert.True(root.TryGetProperty("application_id", out _));
        Assert.True(root.TryGetProperty("document", out _));

        var roundTrip = JsonSerializer.Deserialize<OperationDefinitionRecord>(json)!;
        Assert.Equal(record.Id, roundTrip.Id);
        Assert.Equal(record.ApplicationDbId, roundTrip.ApplicationDbId);
        Assert.Equal(record.Version, roundTrip.Version);
        Assert.Equal("submit_sales_order", roundTrip.Document!.OperationId);
    }

    [Fact]
    public void ExecutionContext_ShouldSerializeServerBuiltFields()
    {
        var context = new OperationExecutionContext
        {
            PrincipalId = Guid.Parse("88888888-8888-8888-8888-888888888888"),
            ActiveDepartmentId = Guid.Parse("99999999-9999-9999-9999-999999999999"),
            CorrelationId = "corr-ctx",
            Source = "http_api"
        };

        var json = JsonSerializer.Serialize(context);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal("88888888-8888-8888-8888-888888888888", root.GetProperty("principal_id").GetString());
        Assert.Equal("99999999-9999-9999-9999-999999999999", root.GetProperty("active_department_id").GetString());
        Assert.Equal("corr-ctx", root.GetProperty("correlation_id").GetString());
        Assert.Equal("http_api", root.GetProperty("source").GetString());
    }
}
