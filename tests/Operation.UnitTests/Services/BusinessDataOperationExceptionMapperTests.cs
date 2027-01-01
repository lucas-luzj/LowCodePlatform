using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.Contracts;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Services;

public sealed class BusinessDataOperationExceptionMapperTests
{
    [Theory]
    [InlineData(BusinessDataErrorCodes.ReferenceInvalid, OperationErrorCodes.ReferenceInvalid, 422)]
    [InlineData(BusinessDataErrorCodes.ReferenceTargetNotFound, OperationErrorCodes.ReferenceInvalid, 422)]
    [InlineData(BusinessDataErrorCodes.ReferenceTargetEntityMismatch, OperationErrorCodes.ReferenceInvalid, 422)]
    [InlineData(BusinessDataErrorCodes.ReferenceTargetApplicationMismatch, OperationErrorCodes.ReferenceInvalid, 422)]
    [InlineData(BusinessDataErrorCodes.SystemFieldWriteForbidden, OperationErrorCodes.FieldForbidden, 403)]
    [InlineData(BusinessDataErrorCodes.Unauthorized, OperationErrorCodes.Forbidden, 403)]
    [InlineData(BusinessDataErrorCodes.PreconditionRequired, OperationErrorCodes.PreconditionFailed, 409)]
    [InlineData(BusinessDataErrorCodes.StorageMappingNotFound, OperationErrorCodes.DefinitionInvalid, 422)]
    [InlineData(BusinessDataErrorCodes.RelationshipDuplicate, OperationErrorCodes.InvariantViolated, 409)]
    [InlineData(BusinessDataErrorCodes.RecordEntityMismatch, OperationErrorCodes.InvariantViolated, 422)]
    [InlineData(BusinessDataErrorCodes.FieldRequired, OperationErrorCodes.InvariantViolated, 422)]
    [InlineData(BusinessDataErrorCodes.RecordDeleteRestricted, OperationErrorCodes.DeleteRestricted, 409)]
    [InlineData(BusinessDataErrorCodes.RecordVersionConflict, OperationErrorCodes.ConcurrencyConflict, 409)]
    [InlineData(BusinessDataErrorCodes.RecordNotFound, OperationErrorCodes.TargetNotFound, 404)]
    [InlineData(BusinessDataErrorCodes.EntityDefinitionNotPublished, OperationErrorCodes.NotPublished, 409)]
    [InlineData(BusinessDataErrorCodes.StorageMappingVersionMismatch, OperationErrorCodes.DefinitionInvalid, 422)]
    [InlineData(BusinessDataErrorCodes.RecordUniqueConstraintViolation, OperationErrorCodes.InvariantViolated, 409)]
    [InlineData(BusinessDataErrorCodes.DatabaseUnavailable, OperationErrorCodes.Failed, 503)]
    [InlineData(BusinessDataErrorCodes.FieldReadOnly, OperationErrorCodes.FieldForbidden, 403)]
    [InlineData(BusinessDataErrorCodes.TransactionRollbackFailed, OperationErrorCodes.OutcomeUnknown, 500)]
    [InlineData(BusinessDataErrorCodes.RequestSizeExceeded, OperationErrorCodes.InputInvalid, 413)]
    public void Map_UsesFrozenOperationCodeAndStatus(string businessDataCode, string expectedCode, int expectedStatus)
    {
        var exception = new BusinessDataException(businessDataCode, "unsafe detail", expectedStatus);

        var mapped = BusinessDataOperationExceptionMapper.Map(exception);

        Assert.Equal(expectedCode, mapped.Code);
        Assert.Equal(expectedStatus, mapped.HttpStatusCode);
        Assert.DoesNotContain("unsafe detail", mapped.Message);
    }

    [Theory]
    [InlineData(499, 500)]
    [InlineData(600, 500)]
    [InlineData(503, 503)]
    public void Map_ConstrainsUnknownHttpStatusToValidServerRange(int sourceStatus, int expectedStatus)
    {
        var mapped = BusinessDataOperationExceptionMapper.Map(
            new BusinessDataException("UNRECOGNIZED_BUSINESS_DATA_ERROR", "unsafe", sourceStatus));

        Assert.Equal(OperationErrorCodes.Failed, mapped.Code);
        Assert.Equal(expectedStatus, mapped.HttpStatusCode);
    }

    [Fact]
    public void Map_HandlesEveryPublishedBusinessDataErrorCodeWithoutLeakingRawDetails()
    {
        var codes = typeof(BusinessDataErrorCodes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.IsLiteral && !field.IsInitOnly)
            .Select(field => field.GetRawConstantValue())
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(codes);
        foreach (var code in codes)
        {
            var mapped = BusinessDataOperationExceptionMapper.Map(
                new BusinessDataException(code, "sensitive raw detail", 500));

            Assert.False(string.IsNullOrWhiteSpace(mapped.Code));
            Assert.InRange(mapped.HttpStatusCode, 400, 599);
            Assert.DoesNotContain("sensitive raw detail", mapped.Message);
        }
    }

    [Fact]
    public void Map_PreservesStructuredDiagnosticsWithoutCopyingRawExceptionMessage()
    {
        var diagnostics = new[]
        {
            new Diagnostic(
                "FIELD_REQUIRED",
                DiagnosticSeverity.Error,
                "sales_order",
                "data.order_no",
                "Field 'order_no' is required.")
        };
        var exception = new BusinessDataException(
            BusinessDataErrorCodes.FieldRequired,
            "raw database or value detail must not leak",
            422,
            diagnostics);

        var mapped = BusinessDataOperationExceptionMapper.Map(exception);

        var diagnostic = Assert.Single(mapped.Diagnostics);
        Assert.Equal("FIELD_REQUIRED", diagnostic.Code);
        Assert.Equal("data.order_no", diagnostic.Path);
        Assert.Equal(OperationDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("Business data validation failed.", diagnostic.Message);
        Assert.DoesNotContain("raw database or value detail", mapped.Message);
        Assert.DoesNotContain("Field 'order_no' is required.", diagnostic.Message);
    }
}
