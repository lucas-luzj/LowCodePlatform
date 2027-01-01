using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Maps BusinessData domain failures to the stable Operation error vocabulary. Messages are
/// deliberately generic; structured field diagnostics are preserved without exposing values.
/// </summary>
public static class BusinessDataOperationExceptionMapper
{
    public static OperationException Map(BusinessDataException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var (code, status, message) = exception.Code switch
        {
            BusinessDataErrorCodes.RecordNotFound
                or BusinessDataErrorCodes.RecordAlreadyDeleted
                or BusinessDataErrorCodes.ApplicationNotFound
                or BusinessDataErrorCodes.EntityDefinitionNotFound
                or BusinessDataErrorCodes.RelationshipNotFound
                => (OperationErrorCodes.TargetNotFound, 404, "The target business record or definition was not found."),
            BusinessDataErrorCodes.EntityDefinitionNotPublished
                => (OperationErrorCodes.NotPublished, 409, "The target business definition is not published."),
            BusinessDataErrorCodes.RecordVersionConflict
                => (OperationErrorCodes.ConcurrencyConflict, 409, "The target business record was modified concurrently."),
            BusinessDataErrorCodes.RecordDeleteRestricted
                => (OperationErrorCodes.DeleteRestricted, 409, "The target business record cannot be deleted because related data restricts deletion."),
            BusinessDataErrorCodes.ReferenceInvalid
                or BusinessDataErrorCodes.ReferenceTargetNotFound
                or BusinessDataErrorCodes.ReferenceTargetEntityMismatch
                or BusinessDataErrorCodes.ReferenceTargetApplicationMismatch
                => (OperationErrorCodes.ReferenceInvalid, 422, "A referenced business record is invalid or unavailable."),
            BusinessDataErrorCodes.FieldReadOnly
                or BusinessDataErrorCodes.SystemFieldWriteForbidden
                => (OperationErrorCodes.FieldForbidden, 403, "The operation attempted to write a protected field."),
            BusinessDataErrorCodes.Unauthorized
                => (OperationErrorCodes.Forbidden, 403, "The operation is not authorized."),
            BusinessDataErrorCodes.PreconditionRequired
                => (OperationErrorCodes.PreconditionFailed, 409, "The operation precondition is not satisfied."),
            BusinessDataErrorCodes.StorageMappingNotFound
                or BusinessDataErrorCodes.StorageMappingVersionMismatch
                or BusinessDataErrorCodes.StorageMappingInvalid
                => (OperationErrorCodes.DefinitionInvalid, 422, "The published business definition has an invalid storage mapping."),
            BusinessDataErrorCodes.RecordUniqueConstraintViolation
                or BusinessDataErrorCodes.RelationshipDuplicate
                => (OperationErrorCodes.InvariantViolated, 409, "The business data operation conflicts with an existing record or relationship."),
            BusinessDataErrorCodes.RecordApplicationMismatch
                or BusinessDataErrorCodes.RecordEntityMismatch
                or BusinessDataErrorCodes.RelationshipCardinalityViolation
                or BusinessDataErrorCodes.UnknownField
                or BusinessDataErrorCodes.FieldRequired
                or BusinessDataErrorCodes.FieldNullNotAllowed
                or BusinessDataErrorCodes.FieldTypeMismatch
                or BusinessDataErrorCodes.FieldValueOutOfRange
                or BusinessDataErrorCodes.FieldValueInvalid
                or BusinessDataErrorCodes.FieldFormatInvalid
                => (OperationErrorCodes.InvariantViolated, 422, "Business data validation failed."),
            BusinessDataErrorCodes.TransactionRollbackFailed
                => (OperationErrorCodes.OutcomeUnknown, 500, "The operation outcome is unknown because transaction rollback failed."),
            BusinessDataErrorCodes.DatabaseUnavailable
                => (OperationErrorCodes.Failed, 503, "The BusinessData storage service is unavailable."),
            BusinessDataErrorCodes.RequestSizeExceeded
                => (OperationErrorCodes.InputInvalid, 413, "The operation input exceeds the permitted size."),
            _ when exception.HttpStatusCode == 403
                => (OperationErrorCodes.Forbidden, 403, "The operation is not authorized."),
            _ when exception.HttpStatusCode == 404
                => (OperationErrorCodes.TargetNotFound, 404, "The target business record or definition was not found."),
            _ when exception.HttpStatusCode == 409
                => (OperationErrorCodes.InvariantViolated, 409, "The business data operation conflicts with the current state."),
            _ when exception.HttpStatusCode == 422
                => (OperationErrorCodes.InvariantViolated, 422, "Business data validation failed."),
            _ when exception.HttpStatusCode == 428
                => (OperationErrorCodes.PreconditionFailed, 409, "The operation precondition is not satisfied."),
            _ when exception.HttpStatusCode == 413
                => (OperationErrorCodes.InputInvalid, 413, "The operation input exceeds the permitted size."),
            _ when exception.HttpStatusCode is >= 500 and <= 599
                => (OperationErrorCodes.Failed, exception.HttpStatusCode, "The BusinessData write failed."),
            _ => (OperationErrorCodes.Failed, 500, "The BusinessData write failed.")
        };

        var diagnostics = exception.Diagnostics
            .Select(diagnostic => new OperationDiagnostic(
                diagnostic.Code,
                OperationDiagnosticSeverity.Error,
                diagnostic.Path,
                "Business data validation failed."))
            .ToArray();

        return new OperationException(code, message, status, diagnostics, exception);
    }
}
