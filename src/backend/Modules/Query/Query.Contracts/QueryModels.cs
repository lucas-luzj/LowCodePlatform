using System.Text.Json;
using System.Text.Json.Serialization;

namespace LowCodePlatform.Query.Contracts;

public sealed record QuerySource(
    [property: JsonPropertyName("entity_id")] string EntityId,
    [property: JsonPropertyName("entity_version")] int? EntityVersion = null);

public sealed record QueryBindingPaginationRequest(
    [property: JsonPropertyName("page")] int? Page = null,
    [property: JsonPropertyName("page_size")] int? PageSize = null,
    [property: JsonPropertyName("cursor")] string? Cursor = null);

public sealed record QueryBindingRequest(
    [property: JsonPropertyName("query_id")] string QueryId,
    [property: JsonPropertyName("query_version")] int QueryVersion,
    [property: JsonPropertyName("module_publication_id")] Guid ModulePublicationId,
    [property: JsonPropertyName("parameters")] IReadOnlyDictionary<string, JsonElement>? Parameters = null,
    [property: JsonPropertyName("pagination")] QueryBindingPaginationRequest? Pagination = null);

public sealed record QueryBindingSnapshot(
    [property: JsonPropertyName("query_id")] string QueryId,
    [property: JsonPropertyName("query_version")] int QueryVersion,
    [property: JsonPropertyName("query_content_hash")] string QueryContentHash,
    [property: JsonPropertyName("entity_id")] string EntityId,
    [property: JsonPropertyName("entity_version")] int EntityVersion,
    [property: JsonPropertyName("entity_content_hash")] string EntityContentHash,
    [property: JsonPropertyName("field_snapshot_hash")] string FieldSnapshotHash,
    [property: JsonPropertyName("module_publication_id")] Guid ModulePublicationId);

public sealed record QueryProjectionItem(
    [property: JsonPropertyName("field_id")] string FieldId,
    [property: JsonPropertyName("alias")] string? Alias = null);

public sealed record QueryRelationshipSpec(
    [property: JsonPropertyName("relationship_id")] string RelationshipId,
    [property: JsonPropertyName("alias")] string Alias,
    [property: JsonPropertyName("mode")] string? Mode = null,
    [property: JsonPropertyName("projection")] IReadOnlyList<QueryProjectionItem>? Projection = null,
    [property: JsonPropertyName("filter")] JsonElement? Filter = null,
    [property: JsonPropertyName("relationships")] IReadOnlyList<QueryRelationshipSpec>? Relationships = null);

public sealed record SortSpec(
    [property: JsonPropertyName("field_id")] string FieldId,
    [property: JsonPropertyName("direction")] string Direction);

public sealed record PaginationSpec(
    [property: JsonPropertyName("mode")] string? Mode = null,
    [property: JsonPropertyName("page")] int? Page = null,
    [property: JsonPropertyName("page_size")] int? PageSize = null,
    [property: JsonPropertyName("cursor")] string? Cursor = null);

public sealed record AggregateSpec(
    [property: JsonPropertyName("function")] string Function,
    [property: JsonPropertyName("field_id")] string? FieldId,
    [property: JsonPropertyName("alias")] string Alias);

public sealed record QueryRequest(
    [property: JsonPropertyName("query_id")] string? QueryId,
    [property: JsonPropertyName("query_version")] int? QueryVersion,
    [property: JsonPropertyName("source")] QuerySource Source,
    [property: JsonPropertyName("projection")] IReadOnlyList<QueryProjectionItem>? Projection = null,
    [property: JsonPropertyName("relationships")] IReadOnlyList<QueryRelationshipSpec>? Relationships = null,
    [property: JsonPropertyName("filter")] JsonElement? Filter = null,
    [property: JsonPropertyName("group_by")] IReadOnlyList<string>? GroupBy = null,
    [property: JsonPropertyName("aggregates")] IReadOnlyList<AggregateSpec>? Aggregates = null,
    [property: JsonPropertyName("sort")] IReadOnlyList<SortSpec>? Sort = null,
    [property: JsonPropertyName("pagination")] PaginationSpec? Pagination = null);

/// <summary>
/// Typed, validated Filter AST produced after JSON Schema and semantic validation.
/// </summary>
public abstract record FilterNode;

public sealed record FilterGroupNode(
    string Operator,
    IReadOnlyList<FilterNode> Conditions) : FilterNode;

public sealed record FilterConditionNode(
    string FieldId,
    string Operator,
    JsonElement? Value,
    IReadOnlyList<JsonElement>? Values) : FilterNode;

public sealed record CompiledSqlParameter(string Name, object? Value, string? DbTypeHint = null);

public sealed record CompiledSqlCommand(
    string Sql,
    IReadOnlyList<CompiledSqlParameter> Parameters,
    string? CountSql = null,
    int TimeoutSeconds = QueryContractConstants.QueryTimeoutSeconds);

public sealed record QueryResultRow(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("version")] long Version,
    [property: JsonPropertyName("data")] IReadOnlyDictionary<string, JsonElement?> Data,
    [property: JsonPropertyName("relations")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, JsonElement?>?>? Relations = null);

public static class QueryFieldPermissionStates
{
    public const string Visible = "visible";
    public const string Masked = "masked";
    public const string ReadOnly = "readonly";
    public const string WriteOnly = "write_only";
    public const string Hidden = "hidden";
}

public sealed record QueryFieldPermissionProjection(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("can_filter")] bool CanFilter,
    [property: JsonPropertyName("can_sort")] bool CanSort,
    [property: JsonPropertyName("can_aggregate")] bool CanAggregate,
    [property: JsonPropertyName("can_export")] bool CanExport,
    [property: JsonPropertyName("can_compute")] bool CanCompute);

public sealed record QueryResultPage(
    [property: JsonPropertyName("items")] IReadOnlyList<QueryResultRow> Items,
    [property: JsonPropertyName("page")] int Page,
    [property: JsonPropertyName("page_size")] int PageSize,
    [property: JsonPropertyName("total_count")] long? TotalCount,
    [property: JsonPropertyName("next_cursor")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? NextCursor = null,
    [property: JsonPropertyName("has_more")] bool HasMore = false,
    [property: JsonPropertyName("field_permissions")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, QueryFieldPermissionProjection>? FieldPermissions = null,
    [property: JsonPropertyName("binding_snapshot")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    QueryBindingSnapshot? BindingSnapshot = null);

public sealed record AggregateResultRow(
    [property: JsonPropertyName("keys")] IReadOnlyDictionary<string, JsonElement?> Keys,
    [property: JsonPropertyName("values")] IReadOnlyDictionary<string, JsonElement?> Values);

public sealed record AggregateQueryResult(
    [property: JsonPropertyName("rows")] IReadOnlyList<AggregateResultRow> Rows,
    [property: JsonPropertyName("total_groups")] int TotalGroups);
