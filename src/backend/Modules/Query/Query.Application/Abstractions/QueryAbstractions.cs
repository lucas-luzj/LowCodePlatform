using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Abstractions;

public sealed record QueryFieldMetadata(
    string FieldId,
    string LogicalType,
    bool IsSystemField,
    string? TargetEntityCode = null,
    int? Precision = null,
    int? Scale = null,
    bool IsDerived = false);

public sealed record QueryRelationshipPlan(
    string Alias,
    string RelationshipCode,
    Guid RelationshipDbId,
    string RelationshipType,
    string Mode,
    string SourceEntityCode,
    Guid SourceEntityDbId,
    string TargetEntityCode,
    Guid TargetEntityDbId,
    string? TargetFieldId,
    bool JoinFromParentAsSource,
    IReadOnlyList<QueryProjectionItem> Projection,
    FilterNode? Filter,
    RecordScopeAst AuthorizedScope,
    IReadOnlyDictionary<string, FieldPolicyRule> FieldPolicies,
    IReadOnlyDictionary<string, QueryFieldMetadata> TargetFields,
    IReadOnlyList<QueryRelationshipPlan> Children);

public sealed record ValidatedQueryPlan(
    Guid ApplicationDbId,
    string ApplicationCode,
    Guid EntityDbId,
    string EntityCode,
    bool IsAggregate,
    IReadOnlyList<QueryProjectionItem> Projection,
    IReadOnlyList<QueryRelationshipPlan> Relationships,
    FilterNode? Filter,
    IReadOnlyList<string> GroupBy,
    IReadOnlyList<AggregateSpec> Aggregates,
    IReadOnlyList<SortSpec> Sort,
    string PaginationMode,
    int Page,
    int PageSize,
    string? Cursor,
    PrincipalContext Principal,
    RecordScopeAst RecordScope,
    IReadOnlyDictionary<string, FieldPolicyRule> FieldPolicies,
    IReadOnlyDictionary<string, QueryFieldMetadata> Fields,
    int EntityDefinitionVersion = 0,
    long AuthorizationPolicyRevision = 0,
    bool AuthorizationPolicyRevisionVerified = false);

/// <summary>
/// Decoded, integrity-verified cursor payload. <see cref="Binding"/> binds the cursor to the
/// normalized query context (application/entity/definition version/filter/sort/projection/
/// principal/active department); <see cref="IssuedAtUnix"/> and <see cref="ExpiresAtUnix"/>
/// bound its lifetime.
/// </summary>
public sealed record QueryCursorPayload(
    IReadOnlyList<string> SortKeys,
    IReadOnlyList<string?> Values,
    string Binding,
    long IssuedAtUnix = 0,
    long ExpiresAtUnix = 0);

/// <summary>
/// Server-side cursor codec. Implementations must sign the payload with a secret key and reject
/// tampered, expired or malformed tokens with <c>QUERY_PAGINATION_INVALID</c>.
/// </summary>
public interface IQueryCursorProtector
{
    string Encode(QueryCursorPayload payload);

    QueryCursorPayload Decode(string cursor);
}

public interface IBqmSchemaValidator
{
    IReadOnlyList<Diagnostic> Validate(JsonElement queryJson);
}

public interface IQueryValidator
{
    Task<ValidatedQueryPlan> ValidateAndAuthorizeAsync(
        string applicationCode,
        QueryRequest request,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);
}

public sealed record SqlFragment(
    string Sql,
    IReadOnlyList<CompiledSqlParameter> Parameters);

public interface IRecordScopeSqlCompiler
{
    SqlFragment Compile(
        string tableAlias,
        RecordScopeAst scope,
        PrincipalContext principal,
        ref int parameterIndex);
}

public interface IQuerySqlCompiler
{
    CompiledSqlCommand Compile(ValidatedQueryPlan plan);
}

public interface IAggregateSqlCompiler
{
    CompiledSqlCommand Compile(ValidatedQueryPlan plan);
}

public interface IQueryExecutor
{
    Task<QueryResultPage> ExecuteListAsync(
        CompiledSqlCommand command,
        ValidatedQueryPlan plan,
        CancellationToken cancellationToken = default);

    Task<AggregateQueryResult> ExecuteAggregateAsync(
        CompiledSqlCommand command,
        ValidatedQueryPlan plan,
        CancellationToken cancellationToken = default);
}

public interface IQueryRuntime
{
    Task<QueryResultPage> QueryAsync(
        string applicationCode,
        JsonElement rawRequest,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);

    Task<AggregateQueryResult> AggregateAsync(
        string applicationCode,
        JsonElement rawRequest,
        PrincipalContext principal,
        CancellationToken cancellationToken = default);
}
