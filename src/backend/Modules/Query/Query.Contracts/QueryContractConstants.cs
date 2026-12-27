namespace LowCodePlatform.Query.Contracts;

public static class QueryContractConstants
{
    public const string ContractRevision = "bqm-query-contract/1.0.0";
    public const string SchemaId = "https://lowcode.local/schemas/query/bqm-query.schema.json";

    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 200;
    public const int MaxRelationDepth = 2;
    public const int MaxRelationshipsPerLevel = 10;
    public const int MaxProjectionFields = 50;
    public const int MaxFilterConditions = 50;
    public const int MaxFilterDepth = 5;
    public const int MaxInListItems = 200;
    public const int MaxSortFields = 5;
    public const int MaxGroupByFields = 5;
    public const int MaxAggregates = 10;
    public const int QueryTimeoutSeconds = 10;
    public const int MaxResultRows = 1000;
    public const int MaxRequestBytes = 256 * 1024;
    public const int MinimumAggregateSampleSize = 1;

    public const string PaginationOffset = "offset";
    public const string PaginationCursor = "cursor";

    public const string RelationModeProject = "project";
    public const string RelationModeExists = "exists";

    public static readonly IReadOnlySet<string> AllowedFilterOperators =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "eq", "ne",
            "gt", "gte", "lt", "lte",
            "contains", "starts_with",
            "in", "not_in",
            "is_null", "is_not_null",
            "between"
        };

    public static readonly IReadOnlySet<string> AllowedGroupOperators =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "and", "or", "not"
        };

    public static readonly IReadOnlySet<string> AllowedAggregateFunctions =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "count", "sum", "avg", "min", "max"
        };

    public static readonly IReadOnlySet<string> AllowedSortDirections =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "asc", "desc"
        };

    public static readonly IReadOnlySet<string> AllowedSystemFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "id",
            "created_by",
            "created_at",
            "modified_by",
            "modified_at",
            "owner_user_id",
            "owner_department_id",
            "version"
        };
}
