using System.Text.Json;
using LowCodePlatform.BusinessModule.Contracts;
using LowCodePlatform.BusinessModule.Infrastructure.Persistence;
using LowCodePlatform.Ui.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Ui.IntegrationTests;

public sealed class BusinessModuleApiTests : UiApiTestBase
{
    private const string ModuleCode = "order_center";
    private const string BusinessApiKey = "ui-business-module-reader-key";
    private const string BusinessRole = "module_designer";

    private string DraftPath =>
        $"/api/v1/management/applications/{ApplicationCode}/business-modules/{ModuleCode}/versions/1/draft";

    [Fact]
    public async Task GetDraft_WithoutA3Permit_Returns403BeforeReadingDraft()
    {
        await SeedDraftAsync();
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.reader.denied",
            BusinessApiKey,
            BusinessRole);

        using var response = await SendAsync(HttpMethod.Get, DraftPath, apiKey: BusinessApiKey);

        Assert.Equal(403, (int)response.StatusCode);
    }

    [Fact]
    public async Task GetDraft_WithExactA3Permit_ReturnsDraft()
    {
        var expected = await SeedDraftAsync();
        await Database.CreateBusinessPrincipalWithRoleAsync(
            "module.reader.allowed",
            BusinessApiKey,
            BusinessRole);
        await Database.CreateResourcePolicyAsync(
            ApplicationId,
            "business_module",
            ModuleCode,
            "read_draft",
            "permit",
            BusinessRole);

        using var response = await SendAsync(HttpMethod.Get, DraftPath, apiKey: BusinessApiKey);

        Assert.Equal(200, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(ModuleCode, body.GetProperty("module_code").GetString());
        Assert.Equal(1, body.GetProperty("module_version").GetInt32());
        Assert.Equal(expected, body.GetProperty("content_hash").GetString());
        Assert.Equal("value", body.GetProperty("content").GetProperty("some").GetString());
    }

    private async Task<string> SeedDraftAsync()
    {
        using var document = JsonDocument.Parse("""{"some":"value"}""");
        var hash = BusinessModuleContentHasher.Compute(document.RootElement);
        var repository = new PostgresBusinessModuleDraftRepository(Database.ConnectionString);
        await repository.SaveDraftAsync(new BusinessModuleDraftWriteRequest(
            ApplicationCode,
            ModuleCode,
            1,
            0,
            document.RootElement,
            hash));
        return hash;
    }
}
