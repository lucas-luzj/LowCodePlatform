using System.Net;
using LowCodePlatform.Query.IntegrationTests.Api;
using LowCodePlatform.Query.IntegrationTests.Support;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Security;

/// <summary>
/// PCR-003: query read paths must resolve published definitions and mappings read-only and must
/// never lazily compile or persist a storage mapping.
/// </summary>
public sealed class QueryReadPathPurityTests : QueryApiTestBase
{
    protected override Task OnInitializedAsync() => SeedSalesDemoAsync();

    [PostgresFact]
    public async Task QueryReadPath_DoesNotWriteStorageMapping()
    {
        var applicationId = await GetApplicationDbIdAsync();
        const string role = "q_purity_reader";
        const string apiKey = "sk-q-purity-reader-key";
        await SavePermitPolicyAsync(applicationId, "customer", role);
        await CreatePrincipalAsync("q.purity.reader", apiKey, role);

        Assert.Equal(0L, await CountStorageMappingsAsync());

        using var response = await QueryAsync("""{ "source": { "entity_id": "customer" } }""", apiKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0L, await CountStorageMappingsAsync());
        Assert.Equal(0L, await CountBusinessRecordsAsync());
    }

    private async Task<long> CountStorageMappingsAsync()
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT COUNT(*) FROM business.storage_mapping", connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
}
