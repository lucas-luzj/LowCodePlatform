using System.Text.Json.Serialization;

namespace LowCodePlatform.Definition.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<DiagnosticSeverity>))]
public enum DiagnosticSeverity
{
    [JsonStringEnumMemberName("error")]
    Error,

    [JsonStringEnumMemberName("warning")]
    Warning,

    [JsonStringEnumMemberName("info")]
    Info
}

public sealed record Diagnostic(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("severity")] DiagnosticSeverity Severity,
    [property: JsonPropertyName("definition_id")] string? DefinitionId,
    [property: JsonPropertyName("path")] string? Path,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("related_definition_id")] string? RelatedDefinitionId = null);

public sealed record ValidationSummary(
    [property: JsonPropertyName("errors")] int Errors,
    [property: JsonPropertyName("warnings")] int Warnings,
    [property: JsonPropertyName("infos")] int Infos);

public sealed record ValidationResult(
    [property: JsonPropertyName("valid")] bool Valid,
    [property: JsonPropertyName("summary")] ValidationSummary Summary,
    [property: JsonPropertyName("diagnostics")] IReadOnlyList<Diagnostic> Diagnostics)
{
    public static ValidationResult FromDiagnostics(IReadOnlyList<Diagnostic> diagnostics)
    {
        var errors = diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
        var warnings = diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
        var infos = diagnostics.Count(d => d.Severity == DiagnosticSeverity.Info);
        return new ValidationResult(errors == 0, new ValidationSummary(errors, warnings, infos), diagnostics);
    }

    public static ValidationResult Ok() => FromDiagnostics([]);
}

public static class DiagnosticCode
{
    // Schema validation
    public const string SchemaJsonInvalid = "SCHEMA_JSON_INVALID";
    public const string SchemaVersionUnsupported = "SCHEMA_VERSION_UNSUPPORTED";
    public const string DefinitionTypeUnsupported = "DEFINITION_TYPE_UNSUPPORTED";
    public const string SchemaValidationFailed = "SCHEMA_VALIDATION_FAILED";

    // Semantic validation (SV-001 ~ SV-015)
    public const string ApplicationIdDuplicate = "APPLICATION_ID_DUPLICATE";
    public const string ApplicationReferenceNotFound = "APPLICATION_REFERENCE_NOT_FOUND";
    public const string EntityIdDuplicate = "ENTITY_ID_DUPLICATE";
    public const string EntityCodeDuplicate = "ENTITY_CODE_DUPLICATE";
    public const string FieldIdDuplicate = "FIELD_ID_DUPLICATE";
    public const string FieldTypeUnknown = "FIELD_TYPE_UNKNOWN";
    public const string FieldDefaultInvalid = "FIELD_DEFAULT_INVALID";
    public const string FieldSystemNameConflict = "FIELD_SYSTEM_NAME_CONFLICT";
    public const string ComputedFieldDefinitionInvalid = "COMPUTED_FIELD_DEFINITION_INVALID";
    public const string ComputedFieldDependencyCycle = "COMPUTED_FIELD_DEPENDENCY_CYCLE";
    public const string ComputedFieldDependencyInvalid = "COMPUTED_FIELD_DEPENDENCY_INVALID";
    public const string ReferenceTargetEntityNotFound = "REFERENCE_TARGET_ENTITY_NOT_FOUND";
    public const string RelationshipSourceEntityNotFound = "RELATIONSHIP_SOURCE_ENTITY_NOT_FOUND";
    public const string RelationshipTargetEntityNotFound = "RELATIONSHIP_TARGET_ENTITY_NOT_FOUND";
    public const string RelationshipMappingFieldNotFound = "RELATIONSHIP_MAPPING_FIELD_NOT_FOUND";
    public const string RelationshipReferenceTargetMismatch = "RELATIONSHIP_REFERENCE_TARGET_MISMATCH";
    public const string RelationshipCardinalityInvalid = "RELATIONSHIP_CARDINALITY_INVALID";
    public const string RelationshipJunctionEntityRequired = "RELATIONSHIP_JUNCTION_ENTITY_REQUIRED";
    public const string RelationshipDeletePolicyInvalid = "RELATIONSHIP_DELETE_POLICY_INVALID";
    public const string DefinitionVersionInvalid = "DEFINITION_VERSION_INVALID";
    public const string QueryEntitySnapshotNotFound = "QUERY_ENTITY_SNAPSHOT_NOT_FOUND";
    public const string QueryEntityContentHashMismatch = "QUERY_ENTITY_CONTENT_HASH_MISMATCH";
    public const string QueryFieldReferenceNotFound = "QUERY_FIELD_REFERENCE_NOT_FOUND";
    public const string QueryParameterInvalid = "QUERY_PARAMETER_INVALID";
    public const string QueryFilterParameterNotDeclared = "QUERY_FILTER_PARAMETER_NOT_DECLARED";
    public const string QueryParameterTypeMismatch = "QUERY_PARAMETER_TYPE_MISMATCH";
    public const string QueryRuntimeVersionUnsupported = "QUERY_RUNTIME_VERSION_UNSUPPORTED";
    public const string QueryPaginationInvalid = "QUERY_PAGINATION_INVALID";
    public const string ApplicationContextMismatch = "APPLICATION_CONTEXT_MISMATCH";

    // Repository / Lifecycle
    public const string DefinitionNotFound = "DEFINITION_NOT_FOUND";
    public const string DefinitionAlreadyExists = "DEFINITION_ALREADY_EXISTS";
    public const string DefinitionVersionConflict = "DEFINITION_VERSION_CONFLICT";
    public const string DefinitionVersionImmutable = "DEFINITION_VERSION_IMMUTABLE";
    public const string ApplicationNotFound = "APPLICATION_NOT_FOUND";
    public const string PreconditionRequired = "PRECONDITION_REQUIRED";
    public const string Unauthorized = "AUTH_UNAUTHORIZED";
}
