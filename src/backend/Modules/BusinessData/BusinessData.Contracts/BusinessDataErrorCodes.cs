namespace LowCodePlatform.BusinessData.Contracts;

/// <summary>
/// Stable error codes defined by DOC-020 Section 16.
/// Clients must branch on these codes rather than localized messages.
/// </summary>
public static class BusinessDataErrorCodes
{
    // 16.1 Definition & Mapping errors
    public const string ApplicationNotFound = "APPLICATION_NOT_FOUND";
    public const string EntityDefinitionNotFound = "ENTITY_DEFINITION_NOT_FOUND";
    public const string EntityDefinitionNotPublished = "ENTITY_DEFINITION_NOT_PUBLISHED";
    public const string StorageMappingNotFound = "STORAGE_MAPPING_NOT_FOUND";
    public const string StorageMappingVersionMismatch = "STORAGE_MAPPING_VERSION_MISMATCH";
    public const string StorageMappingInvalid = "STORAGE_MAPPING_INVALID";

    // 16.2 Field value errors
    public const string UnknownField = "UNKNOWN_FIELD";
    public const string SystemFieldWriteForbidden = "SYSTEM_FIELD_WRITE_FORBIDDEN";
    public const string FieldReadOnly = "FIELD_READ_ONLY";
    public const string FieldRequired = "FIELD_REQUIRED";
    public const string FieldNullNotAllowed = "FIELD_NULL_NOT_ALLOWED";
    public const string FieldTypeMismatch = "FIELD_TYPE_MISMATCH";
    public const string FieldValueOutOfRange = "FIELD_VALUE_OUT_OF_RANGE";
    public const string FieldValueInvalid = "FIELD_VALUE_INVALID";
    public const string FieldFormatInvalid = "FIELD_FORMAT_INVALID";

    // 16.3 Reference & Relationship errors
    public const string ReferenceTargetNotFound = "REFERENCE_TARGET_NOT_FOUND";
    public const string ReferenceTargetEntityMismatch = "REFERENCE_TARGET_ENTITY_MISMATCH";
    public const string ReferenceTargetApplicationMismatch = "REFERENCE_TARGET_APPLICATION_MISMATCH";
    public const string ReferenceInvalid = "REFERENCE_INVALID";
    public const string RelationshipNotFound = "RELATIONSHIP_NOT_FOUND";
    public const string RelationshipCardinalityViolation = "RELATIONSHIP_CARDINALITY_VIOLATION";
    public const string RelationshipDuplicate = "RELATIONSHIP_DUPLICATE";

    // 16.4 Record errors
    public const string RecordNotFound = "RECORD_NOT_FOUND";
    public const string RecordAlreadyDeleted = "RECORD_ALREADY_DELETED";
    public const string RecordVersionConflict = "RECORD_VERSION_CONFLICT";
    public const string RecordDeleteRestricted = "RECORD_DELETE_RESTRICTED";
    public const string RecordApplicationMismatch = "RECORD_APPLICATION_MISMATCH";
    public const string RecordEntityMismatch = "RECORD_ENTITY_MISMATCH";
    public const string RecordUniqueConstraintViolation = "RECORD_UNIQUE_CONSTRAINT_VIOLATION";

    // 16.5 Concurrency, Auth, Transaction & System errors
    public const string PreconditionRequired = "PRECONDITION_REQUIRED";
    public const string Unauthorized = "AUTH_UNAUTHORIZED";
    public const string TransactionFailed = "TRANSACTION_FAILED";
    public const string TransactionRollbackFailed = "TRANSACTION_ROLLBACK_FAILED";
    public const string StorageOperationFailed = "STORAGE_OPERATION_FAILED";
    public const string IndexCreationFailed = "INDEX_CREATION_FAILED";
    public const string DatabaseUnavailable = "DATABASE_UNAVAILABLE";
    public const string RequestSizeExceeded = "REQUEST_SIZE_EXCEEDED";
}
