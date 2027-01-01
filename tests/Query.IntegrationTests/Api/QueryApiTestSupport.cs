using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Infrastructure.Security;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Query.IntegrationTests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Query.IntegrationTests.Api;

internal sealed class QueryApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _apiKey;
    private readonly Guid _operatorId;

    public QueryApiFactory(string connectionString, string apiKey, Guid operatorId)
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
                ["Database:ConnectionStringEnvVar"] = "LOWCODE_QUERY_API_TEST_UNUSED_ENV_VAR",
                ["Admin:ApiKey"] = _apiKey,
                ["Admin:OperatorId"] = _operatorId.ToString("D"),
                ["Query:CursorSigningKey"] = "query-api-test-cursor-signing-key-0123456789"
            });
        });
    }
}

public abstract class QueryApiTestBase : IAsyncLifetime
{
    protected const string DefaultApiKey = "query-test-admin-key";
    protected const string RuntimeWriterApiKey = "sk-query-runtime-writer-key";
    protected const string SalesDemoApplication = "sales_demo";
    protected static readonly Guid DefaultOperatorId = Guid.Parse("33333333-3333-4333-8333-333333333333");
    protected static readonly Guid RuntimeWriterId = Guid.Parse("33333333-3333-4333-8333-333333333334");

    private readonly AuthorizationTestDatabase _database = new();
    private QueryApiFactory? _factory;

    protected HttpClient Client { get; private set; } = null!;

    internal AuthorizationTestDatabase Database => _database;

    public async Task InitializeAsync()
    {
        await _database.InitializeAsync(GetType());

        // Business runtime endpoints reject the shared bootstrap Admin key, so record seeding
        // and runtime calls use an independent database-backed principal API key.
        var writerHash = ApiKeyHasher.ComputeSha256Hex(RuntimeWriterApiKey);
        await _database.ExecuteSqlAsync(
            $$"""
            INSERT INTO auth.principal (id, username, display_name, api_key_hash, is_active)
            VALUES ('33333333-3333-4333-8333-333333333334', 'runtime.writer', 'Runtime Writer',
                    '{{writerHash}}', TRUE)
            ON CONFLICT (username) DO NOTHING;
            """);

        _factory = new QueryApiFactory(_database.ConnectionString, DefaultApiKey, DefaultOperatorId);
        Client = _factory.CreateClient();
        await OnInitializedAsync();
        await SeedRuntimeWriterAuthorizationAsync();
    }

    protected virtual Task OnInitializedAsync() => Task.CompletedTask;

    private async Task SeedRuntimeWriterAuthorizationAsync()
    {
        // RuntimeWriter is a dedicated fixture-only data seeding principal. The legacy CRUD
        // endpoints now enforce the same independent application/entity/row/field gates as
        // other business entry points, so give this principal an explicit least-purpose role
        // for the four entities used by Query integration fixtures.
        const string roleCode = "query_runtime_writer";
        await CreateRoleAsync(roleCode);
        await Database.AssignRoleAsync(RuntimeWriterId, roleCode);

        Guid? applicationId;
        await using (var connection = await Database.OpenConnectionAsync())
        await using (var command = new NpgsqlCommand(
            "SELECT id FROM definition.application WHERE application_code = @application_code",
            connection))
        {
            command.Parameters.AddWithValue("application_code", SalesDemoApplication);
            var value = await command.ExecuteScalarAsync();
            applicationId = value is Guid id ? id : null;
        }

        // Some focused Query tests do not import sales_demo and never use CreateRecordAsync.
        if (applicationId is not { } appId)
        {
            return;
        }

        foreach (var entityCode in new[] { "customer", "product", "sales_order", "sales_order_item" })
        {
            await Database.Policies.SavePolicyAsync(new EntityAccessPolicy(
                Id: Guid.NewGuid(),
                ApplicationId: appId,
                EntityCode: entityCode,
                RoleCode: roleCode,
                Effect: AuthorizationContractConstants.EffectPermit,
                RecordScope: RecordScopeAst.All(),
                FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
                AllowAggregate: true,
                Priority: 100,
                IsActive: true));
        }

        await using var policyConnection = await Database.OpenConnectionAsync();
        await using var policyCommand = new NpgsqlCommand(
            """
            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            VALUES
                (gen_random_uuid(), @application_id, 'application', 'sales_demo', 'access', 'permit',
                 'role', @role_code, 'global', NULL, 'active')
            ON CONFLICT DO NOTHING;

            INSERT INTO auth.resource_policy_revision (application_id, revision)
            VALUES (@application_id, 1)
            ON CONFLICT (application_id) DO UPDATE
            SET revision = auth.resource_policy_revision.revision + 1,
                updated_at = now();
            """,
            policyConnection);
        policyCommand.Parameters.AddWithValue("application_id", appId);
        policyCommand.Parameters.AddWithValue("role_code", roleCode);
        await policyCommand.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        Client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _database.DisposeAsync();
    }

    protected Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        string? json = null,
        string? apiKey = DefaultApiKey,
        Action<HttpRequestMessage>? configure = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (apiKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        configure?.Invoke(request);
        return Client.SendAsync(request);
    }

    protected Task<HttpResponseMessage> QueryAsync(
        string json,
        string? apiKey = DefaultApiKey,
        Action<HttpRequestMessage>? configure = null) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/v1/runtime/applications/{SalesDemoApplication}/query",
            json,
            apiKey,
            configure);

    protected Task<HttpResponseMessage> AggregateAsync(
        string json,
        string? apiKey = DefaultApiKey,
        Action<HttpRequestMessage>? configure = null) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/v1/runtime/applications/{SalesDemoApplication}/query/aggregate",
            json,
            apiKey,
            configure);

    protected static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    protected static async Task<JsonElement> AssertErrorAsync(
        HttpResponseMessage response,
        int expectedStatusCode,
        string expectedCode)
    {
        Assert.Equal(expectedStatusCode, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(expectedCode, body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
        var correlationId = body.GetProperty("correlation_id").GetString();
        Assert.False(string.IsNullOrWhiteSpace(correlationId));
        Assert.False(body.TryGetProperty("stackTrace", out _));
        return body;
    }

    protected async Task SeedSalesDemoAsync()
    {
        var packageDirectory = Path.Combine(
            FindRepositoryRoot(),
            "definitions",
            "applications",
            "sales-demo");
        var files = Directory
            .EnumerateFiles(packageDirectory, "*.json", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(8, files.Count);

        var body = "[" + string.Join(",", files.Select(File.ReadAllText)) + "]";
        var importResponse = await SendAsync(HttpMethod.Post, "/api/v1/management/packages/import", body);
        Assert.Equal(201, (int)importResponse.StatusCode);

        foreach (var entity in new[] { "customer", "product", "sales_order", "sales_order_item" })
        {
            await PublishDefinitionAsync("entity", entity);
        }

        foreach (var relationship in new[] { "customer_orders", "order_items", "item_product" })
        {
            await PublishDefinitionAsync("relationship", relationship);
        }
    }

    protected async Task PublishDefinitionAsync(string definitionType, string definitionId)
    {
        var response = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/definitions/{SalesDemoApplication}/{definitionType}/{Uri.EscapeDataString(definitionId)}/publish");
        Assert.Equal(200, (int)response.StatusCode);
    }

    protected async Task<Guid> GetApplicationDbIdAsync(string applicationCode = SalesDemoApplication)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "SELECT id FROM definition.application WHERE application_code = @code",
            connection);
        command.Parameters.AddWithValue("code", applicationCode);
        var value = await command.ExecuteScalarAsync();
        return value is Guid id ? id : throw new InvalidOperationException("Application was not found.");
    }

    protected async Task CreateRoleAsync(string roleCode)
    {
        var exists = await RoleExistsAsync(roleCode);
        if (!exists)
        {
            await Database.CreateRoleAsync(roleCode);
        }
    }

    protected async Task<bool> RoleExistsAsync(string roleCode)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT COUNT(*) FROM auth.role WHERE code = @code", connection);
        command.Parameters.AddWithValue("code", roleCode);
        var count = Convert.ToInt64(await command.ExecuteScalarAsync());
        return count > 0;
    }

    protected async Task<Guid> CreatePrincipalAsync(
        string username,
        string rawApiKey,
        string roleCode,
        Guid? departmentId = null)
    {
        await CreateRoleAsync(roleCode);
        var principalId = await Database.CreatePrincipalAsync(
            username,
            ApiKeyHasher.ComputeSha256Hex(rawApiKey),
            isActive: true,
            departmentId: departmentId,
            displayName: username);
        await Database.AssignRoleAsync(principalId, roleCode);

        // Every query test principal starts with application access; individual tests
        // then exercise entity-level permits/denies independently.
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            SELECT gen_random_uuid(), app.id, 'application', app.application_code, 'access', 'permit',
                   'role', @role_code, 'global', NULL, 'active'
            FROM definition.application app
            WHERE app.application_code = 'sales_demo'
            ON CONFLICT DO NOTHING;

            INSERT INTO auth.resource_policy_revision (application_id, revision)
            SELECT app.id, 1
            FROM definition.application app
            WHERE app.application_code = 'sales_demo'
            ON CONFLICT (application_id) DO UPDATE
            SET revision = auth.resource_policy_revision.revision + 1,
                updated_at = now();
            """,
            connection);
        command.Parameters.AddWithValue("role_code", roleCode);
        await command.ExecuteNonQueryAsync();
        return principalId;
    }

    protected async Task SavePermitPolicyAsync(
        Guid applicationId,
        string entityCode,
        string roleCode,
        RecordScopeAst? recordScope = null,
        IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies = null,
        bool allowAggregate = false)
    {
        var policy = new EntityAccessPolicy(
            Id: Guid.NewGuid(),
            ApplicationId: applicationId,
            EntityCode: entityCode,
            RoleCode: roleCode,
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: recordScope ?? RecordScopeAst.All(),
            FieldPolicies: fieldPolicies ?? new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: allowAggregate,
            Priority: 100,
            IsActive: true);
        await Database.Policies.SavePolicyAsync(policy);

        // Query authorization is conjunctive: grant application.access independently
        // from the entity-level read policy created above.
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            VALUES
                (gen_random_uuid(), @application_id, 'application', 'sales_demo', 'access', 'permit',
                 'role', @role_code, 'global', NULL, 'active')
            ON CONFLICT DO NOTHING;

            INSERT INTO auth.resource_policy_revision (application_id, revision)
            VALUES (@application_id, 1)
            ON CONFLICT (application_id) DO UPDATE
            SET revision = auth.resource_policy_revision.revision + 1,
                updated_at = now();
            """,
            connection);
        command.Parameters.AddWithValue("application_id", applicationId);
        command.Parameters.AddWithValue("role_code", roleCode);
        await command.ExecuteNonQueryAsync();
    }

    protected Task<Guid> CreateRecordAsync(string entityCode, string dataJson) =>
        SeedBusinessRecordAsync(entityCode, dataJson, RuntimeWriterApiKey);

    /// <summary>
    /// Seeds query-test data directly into the isolated PostgreSQL test database.
    /// Query tests exercise BQM read authorization; they must not use the disabled legacy
    /// runtime write API merely to arrange fixtures. Production writes remain Operation-only.
    /// </summary>
    protected async Task<Guid> SeedBusinessRecordAsync(string entityCode, string dataJson, string ownerApiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerApiKey);

        var factory = _factory
            ?? throw new InvalidOperationException("The Query test API factory is not initialized.");
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var identityResolver = services.GetRequiredService<IRecordIdentityResolver>();
        var mappingResolver = services.GetRequiredService<IStorageMappingResolver>();
        var entity = await identityResolver.ResolvePublishedEntityAsync(
            SalesDemoApplication,
            entityCode,
            cancellationToken: CancellationToken.None);
        var principalHash = ApiKeyHasher.ComputeSha256Hex(ownerApiKey);
        Guid ownerPrincipalId;
        Guid? ownerDepartmentId;
        await using (var connection = await Database.OpenConnectionAsync())
        await using (var command = new NpgsqlCommand(
            """
            SELECT id, department_id
            FROM auth.principal
            WHERE api_key_hash = @principal_hash AND is_active = TRUE
            """,
            connection))
        {
            command.Parameters.AddWithValue("principal_hash", principalHash);
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
            {
                throw new InvalidOperationException(
                    $"Could not seed query fixture for entity '{entityCode}': active owner principal was not found.");
            }

            ownerPrincipalId = reader.GetGuid(0);
            ownerDepartmentId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
        }

        var context = new BusinessExecutionContext
        {
            ExecutionId = Guid.NewGuid(),
            PrincipalId = ownerPrincipalId,
            InitiatorId = ownerPrincipalId,
            CurrentDepartmentId = ownerDepartmentId,
            Source = "query-integration-test-fixture",
            CorrelationId = Guid.NewGuid().ToString("N"),
            ApplicationReleaseId = string.Empty
        };
        var mapping = await mappingResolver.ResolveOrCompileAsync(
            entity,
            context,
            CancellationToken.None);

        return await Database.SeedBusinessRecordAsync(
            entity.ApplicationDbId,
            entity.EntityCode,
            ownerPrincipalId,
            entity.DefinitionVersion,
            mapping.MappingVersion,
            dataJson);
    }

    protected async Task SetOwnerDepartmentAsync(Guid recordId, Guid departmentId)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "UPDATE business.business_record SET owner_department_id = @department_id WHERE id = @id",
            connection);
        command.Parameters.AddWithValue("department_id", departmentId);
        command.Parameters.AddWithValue("id", recordId);
        var affected = await command.ExecuteNonQueryAsync();
        Assert.Equal(1, affected);
    }

    protected async Task<long> CountBusinessRecordsAsync()
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT COUNT(*) FROM business.business_record", connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "global.json"))
                && Directory.Exists(Path.Combine(directory.FullName, "definitions", "applications", "sales-demo")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            "Repository root containing 'definitions/applications/sales-demo' was not found.");
    }
}
