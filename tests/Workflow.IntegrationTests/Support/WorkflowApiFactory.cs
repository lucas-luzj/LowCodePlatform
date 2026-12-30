using LowCodePlatform.Workflow.Application.DependencyInjection;
using LowCodePlatform.Workflow.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LowCodePlatform.Workflow.IntegrationTests.Support;

public sealed class WorkflowApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _apiKey;
    private readonly Guid _operatorId;
    private readonly Action<IServiceCollection>? _configureServices;

    public WorkflowApiFactory(
        string connectionString,
        string apiKey,
        Guid operatorId,
        Action<IServiceCollection>? configureServices = null)
    {
        _connectionString = connectionString;
        _apiKey = apiKey;
        _operatorId = operatorId;
        _configureServices = configureServices;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSQL"] = _connectionString,
                ["Database:ConnectionStringEnvVar"] = "LOWCODE_WORKFLOW_API_TEST_UNUSED_ENV_VAR",
                ["Admin:ApiKey"] = _apiKey,
                ["Admin:OperatorId"] = _operatorId.ToString("D"),
                ["Query:CursorSigningKey"] = "workflow-api-test-cursor-signing-key-0123456789",
                // Migration window regression: workflow scenario seeding still uses legacy runtime records.
                ["Runtime:LegacyRecordWrites:Enabled"] = "true"
            });
        });

        builder.ConfigureTestServices(services =>
        {
            services.AddWorkflowApplication();
            services.AddWorkflowInfrastructure();
            _configureServices?.Invoke(services);
        });
    }
}
