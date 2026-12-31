using System.Net;
using System.Net.Http;
using LowCodePlatform.BusinessData.IntegrationTests.Api;
using LowCodePlatform.BusinessData.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.BusinessData.IntegrationTests.Security;

public sealed class RuntimeInactivePrincipalTests : RuntimeApiTestBase
{
    [PostgresFact]
    public async Task RuntimeRecordRead_InactivePrincipalIsRejectedBeforeDataAccess()
    {
        await ExecuteSqlAsync(
            $"UPDATE auth.principal SET is_active = FALSE WHERE id = '{DefaultOperatorId:D}';");

        using var response = await SendAsync(
            HttpMethod.Get,
            $"/api/v1/runtime/applications/sales_demo/entities/customer/records/{Guid.NewGuid():D}");

        await AssertErrorAsync(response, (int)HttpStatusCode.Unauthorized, "AUTH_UNAUTHORIZED");
    }
}
