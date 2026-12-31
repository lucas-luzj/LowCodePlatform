using System.Text;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Application.Compilation;
using LowCodePlatform.Query.Contracts;
using LowCodePlatform.Query.Infrastructure.Persistence;
using LowCodePlatform.Query.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Api;

public sealed class PostgresQueryExecutorTests
{
    private static readonly IQueryCursorProtector CursorProtector =
        new HmacQueryCursorProtector(Encoding.UTF8.GetBytes("query-integration-test-cursor-signing-key-012345"));

    private static ValidatedQueryPlan CreatePlan() => new(
        ApplicationDbId: Guid.NewGuid(),
        ApplicationCode: "sales_demo",
        EntityDbId: Guid.NewGuid(),
        EntityCode: "sales_order",
        IsAggregate: false,
        Projection: [],
        Relationships: [],
        Filter: null,
        GroupBy: [],
        Aggregates: [],
        Sort: [],
        PaginationMode: QueryContractConstants.PaginationOffset,
        Page: 1,
        PageSize: QueryContractConstants.DefaultPageSize,
        Cursor: null,
        Principal: new PrincipalContext(
            Guid.NewGuid(),
            "timeout.user",
            "Timeout User",
            null,
            ["reader"],
            [],
            true),
        RecordScope: RecordScopeAst.All(),
        FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
        Fields: new Dictionary<string, QueryFieldMetadata>(StringComparer.Ordinal));

    [PostgresFact]
    public async Task ExecuteListAsync_WhenCommandTimesOut_MapsToQueryTimeout()
    {
        var database = new AuthorizationTestDatabase();
        await database.InitializeAsync(GetType());
        try
        {
            var executor = new PostgresQueryExecutor(database.ConnectionString, CursorProtector);
            var command = new CompiledSqlCommand(
                "SELECT gen_random_uuid() AS r0_id, 1::bigint AS r0_version, '{}'::jsonb AS r0_data FROM (SELECT pg_sleep(3)) AS s",
                Parameters: [],
                CountSql: null,
                TimeoutSeconds: 1);

            var exception = await Assert.ThrowsAsync<QueryException>(
                () => executor.ExecuteListAsync(command, CreatePlan()));

            Assert.Equal(QueryErrorCodes.QueryTimeout, exception.Code);
            Assert.Equal(504, exception.HttpStatusCode);
        }
        finally
        {
            await database.DisposeAsync();
        }
    }
}
