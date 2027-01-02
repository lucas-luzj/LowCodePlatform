namespace LowCodePlatform.Query.Contracts;

public static class QueryErrorCodes
{
    public const string QuerySchemaInvalid = "QUERY_SCHEMA_INVALID";
    public const string QueryEntityNotFound = "QUERY_ENTITY_NOT_FOUND";
    public const string QueryEntityNotPublished = "QUERY_ENTITY_NOT_PUBLISHED";
    public const string QueryFieldUnknown = "QUERY_FIELD_UNKNOWN";
    public const string QueryFieldForbidden = "QUERY_FIELD_FORBIDDEN";
    public const string QueryFieldUsageForbidden = "QUERY_FIELD_USAGE_FORBIDDEN";
    public const string QueryDerivedFieldUnsupported = "QUERY_DERIVED_FIELD_UNSUPPORTED";
    public const string QueryComputedFieldSnapshotUnavailable = "QUERY_COMPUTED_FIELD_SNAPSHOT_UNAVAILABLE";
    public const string QueryComputedFieldEvaluationFailed = "QUERY_COMPUTED_FIELD_EVALUATION_FAILED";
    public const string QueryOperatorUnsupported = "QUERY_OPERATOR_UNSUPPORTED";
    public const string QueryValueTypeMismatch = "QUERY_VALUE_TYPE_MISMATCH";
    public const string QueryRelationshipNotFound = "QUERY_RELATIONSHIP_NOT_FOUND";
    public const string QueryRelationshipCycle = "QUERY_RELATIONSHIP_CYCLE";
    public const string QueryRelationshipDepthExceeded = "QUERY_RELATIONSHIP_DEPTH_EXCEEDED";
    public const string QueryFanoutRisk = "QUERY_FANOUT_RISK";
    public const string QueryCurrencyMixingForbidden = "QUERY_CURRENCY_MIXING_FORBIDDEN";
    public const string QueryAggregateInvalid = "QUERY_AGGREGATE_INVALID";
    public const string QueryBudgetExceeded = "QUERY_BUDGET_EXCEEDED";
    public const string QueryPaginationInvalid = "QUERY_PAGINATION_INVALID";
    public const string QuerySortInvalid = "QUERY_SORT_INVALID";
    public const string QueryTimeout = "QUERY_TIMEOUT";
    public const string QueryRequestSizeExceeded = "QUERY_REQUEST_SIZE_EXCEEDED";
    public const string QueryDefinitionNotFound = "QUERY_DEFINITION_NOT_FOUND";
    public const string QueryDefinitionSnapshotInvalid = "QUERY_DEFINITION_SNAPSHOT_INVALID";
    public const string QueryModulePublicationNotFound = "QUERY_MODULE_PUBLICATION_NOT_FOUND";
    public const string QueryBindingNotInModulePublication = "QUERY_BINDING_NOT_IN_MODULE_PUBLICATION";
    public const string QueryParameterInvalid = "QUERY_PARAMETER_INVALID";
    public const string QueryParameterMissing = "QUERY_PARAMETER_MISSING";
    public const string QueryParameterUndeclared = "QUERY_PARAMETER_UNDECLARED";
}
