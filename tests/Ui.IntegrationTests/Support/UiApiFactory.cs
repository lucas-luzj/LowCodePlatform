using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace LowCodePlatform.Ui.IntegrationTests.Support;

public sealed class UiApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _apiKey;
    private readonly Guid _operatorId;

    public UiApiFactory(string connectionString, string apiKey, Guid operatorId)
    {
        _connectionString = connectionString;
        _apiKey = apiKey;
        _operatorId = operatorId;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSQL"] = _connectionString,
                ["Database:ConnectionStringEnvVar"] = "LOWCODE_UI_API_TEST_UNUSED_ENV_VAR",
                ["Admin:ApiKey"] = _apiKey,
                ["Admin:OperatorId"] = _operatorId.ToString("D"),
                ["Query:CursorSigningKey"] = "ui-api-test-cursor-signing-key-0123456789abcdef"
            });
        });
    }
}
