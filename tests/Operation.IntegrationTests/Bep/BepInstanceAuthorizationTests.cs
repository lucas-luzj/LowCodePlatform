using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.Application.Validation;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.Bep;

public sealed class BepInstanceAuthorizationTests : OperationApiTestBase
{
    private const string OperationBepId = "bep_instance_auth_operation";
    private const string BootstrapForbiddenCode = "AUTH_BOOTSTRAP_CREDENTIAL_FORBIDDEN";

    private const string OperationBepDefinition = """
        {
          "bep_id": "bep_instance_auth_operation",
          "version": 1,
          "name": "instance auth operation",
          "nodes": [
            {
              "node_id": "n_op",
              "type": "operation",
              "config": {
                "operation_id": "submit_sales_order",
                "operation_version": 1,
                "input_mapping": { "confirm": { "kind": "literal", "value": true } }
              }
            },
            { "node_id": "n_end", "type": "end" }
          ],
          "edges": [
            { "from": "n_op", "to": "n_end" }
          ]
        }
        """;

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static BepDefinitionDocument ParseBep(string json) =>
        JsonSerializer.Deserialize<BepDefinitionDocument>(json)
        ?? throw new InvalidOperationException("BEP JSON could not be deserialized.");

    private PrincipalContext OperatorPrincipal() => new(
        OperatorId,
        "sales.operator",
        "Sales Operator",
        DepartmentId,
        [SalesOperatorRole],
        [],
        IsActive: true,
        DepartmentMemberships: [new DepartmentMembership(DepartmentId, IsPrimary: true)]);

    private PrincipalContext OutsiderPrincipal() => new(
        DeniedPrincipalId,
        "sales.viewer",
        "Sales Viewer",
        DepartmentId,
        [ViewerRole],
        [],
        IsActive: true,
        DepartmentMemberships: [new DepartmentMembership(DepartmentId, IsPrimary: true)]);

    private async Task<T> WithServicesAsync<T>(
        Func<IServiceProvider, Task<T>> action,
        Action<IServiceCollection>? configureServices = null)
    {
        await using var factory = new OperationApiFactory(
            Database.ConnectionString,
            DefaultApiKey,
            DefaultOperatorId,
            configureServices);
        using var scope = factory.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private async Task RegisterOperationBepAsync()
    {
        await WithServicesAsync(async services =>
        {
            var repository = services.GetRequiredService<IBepDefinitionRepository>();
            var document = ParseBep(OperationBepDefinition);
            await repository.RegisterDraftAsync(SalesDemoApplication, document, DefaultOperatorId);
            await repository.PublishAsync(SalesDemoApplication, OperationBepId, 1, DefaultOperatorId);
            return true;
        });
    }

    private async Task<Guid> CreateInterruptedInstanceAsync(Guid? targetOrderId = null)
    {
        var orderId = targetOrderId ?? OrderId;
        var correlationId = Guid.NewGuid().ToString("N");
        var operationStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowFactory = new OperationApiFactory(
            Database.ConnectionString,
            DefaultApiKey,
            DefaultOperatorId,
            services => UseDelayingOperationRuntime(
                services,
                TimeSpan.FromSeconds(5),
                () => operationStarted.TrySetResult(true)));
        try
        {
            using var scope = slowFactory.Services.CreateScope();
            var runtime = scope.ServiceProvider.GetRequiredService<IBepRuntime>();
            using var cancellation = new CancellationTokenSource();
            var contextJson = $$"""{ "target_record_id": "{{orderId:D}}", "expected_version": 1 }""";
            var startTask = runtime.StartAsync(
                new BepStartCommand(
                    SalesDemoApplication,
                    OperationBepId,
                    null,
                    null,
                    ParseJson(contextJson),
                    OperatorPrincipal(),
                    correlationId),
                cancellation.Token);
            await operationStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startTask);
        }
        finally
        {
            await slowFactory.DisposeAsync();
        }

        var instanceId = await QueryScalarGuidAsync(
            "SELECT id FROM operation.bep_instance WHERE correlation_id = @correlation_id",
            ("correlation_id", correlationId));
        Assert.NotEqual(Guid.Empty, instanceId);
        return instanceId;
    }

    private async Task<Guid> QueryScalarGuidAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is Guid id ? id : Guid.Empty;
    }

    private static void UseDelayingOperationRuntime(IServiceCollection services, TimeSpan delay, Action? onStarted = null)
    {
        services.AddScoped<IOperationRuntime>(sp => new DelayingOperationRuntime(
            new OperationRuntime(
                sp.GetRequiredService<IOperationDefinitionRepository>(),
                sp.GetRequiredService<IApplicationRepository>(),
                sp.GetRequiredService<IOperationTransactionRunner>(),
                sp.GetRequiredService<IAuthorizationPdp>(),
                sp.GetRequiredService<IApplicationAccessEvaluator>(),
                sp.GetRequiredService<IRecordAuthorizationEvaluator>(),
                sp.GetRequiredService<IFieldAccessEvaluator>(),
                sp.GetRequiredService<IRecordIdentityResolver>(),
                sp.GetRequiredService<IBusinessDataWritePort>(),
                sp.GetRequiredService<IWorkflowActionPort>(),
                sp.GetRequiredService<IBepDefinitionRepository>(),
                sp.GetRequiredService<OperationDefinitionValidator>(),
                sp.GetRequiredService<OperationReplayOutputProjector>(),
                sp.GetRequiredService<IOperationFaultInjector>(),
                sp.GetRequiredService<TimeProvider>()),
            delay,
            onStarted));
    }

    [PostgresFact]
    public async Task Bep_I01_Initiator_GetAndResume_Succeeds()
    {
        await RegisterOperationBepAsync();
        var instanceId = await CreateInterruptedInstanceAsync();

        await WithServicesAsync(async services =>
        {
            var runtime = services.GetRequiredService<IBepRuntime>();
            var loaded = await runtime.GetInstanceAsync(instanceId, OperatorPrincipal());
            Assert.NotNull(loaded);
            Assert.Equal(instanceId, loaded!.InstanceId);
            Assert.Equal("Running", loaded.Status);

            var resumed = await runtime.ResumeAsync(instanceId, OperatorPrincipal());
            Assert.Equal("Succeeded", resumed.Status);
            Assert.Equal("Succeeded", resumed.Nodes.Single(node => node.NodeId == "n_op").Status);
            Assert.Equal("Succeeded", resumed.Nodes.Single(node => node.NodeId == "n_end").Status);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_I02_UnrelatedUser_GetAndResume_ForbiddenAndUnchanged()
    {
        await RegisterOperationBepAsync();
        var instanceId = await CreateInterruptedInstanceAsync();

        var before = await WithServicesAsync(async services =>
        {
            var runtime = services.GetRequiredService<IBepRuntime>();
            return await runtime.GetInstanceAsync(instanceId, OperatorPrincipal());
        });
        Assert.NotNull(before);
        Assert.Equal("Running", before!.Status);

        await WithServicesAsync(async services =>
        {
            var runtime = services.GetRequiredService<IBepRuntime>();

            var getError = await Assert.ThrowsAsync<OperationException>(
                () => runtime.GetInstanceAsync(instanceId, OutsiderPrincipal()));
            Assert.Equal(BepRuntimeErrorCodes.Forbidden, getError.Code);
            Assert.Equal(403, getError.HttpStatusCode);

            var resumeError = await Assert.ThrowsAsync<OperationException>(
                () => runtime.ResumeAsync(instanceId, OutsiderPrincipal()));
            Assert.Equal(BepRuntimeErrorCodes.Forbidden, resumeError.Code);
            Assert.Equal(403, resumeError.HttpStatusCode);

            var after = await runtime.GetInstanceAsync(instanceId, OperatorPrincipal());
            Assert.NotNull(after);
            Assert.Equal(before.Status, after!.Status);
            Assert.Equal(before.Nodes.Count, after.Nodes.Count);
            foreach (var node in before.Nodes)
            {
                var currentNode = after.Nodes.Single(candidate => candidate.NodeId == node.NodeId);
                Assert.Equal(node.Status, currentNode.Status);
                Assert.Equal(node.Attempt, currentNode.Attempt);
            }

            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_I03_DepartmentManager_GetAndResume_Succeeds()
    {
        await RegisterOperationBepAsync();
        var instanceId = await CreateInterruptedInstanceAsync();

        await Database.CreateRoleAsync("bep_dept_manager_probe");
        var managerId = await Database.CreatePrincipalAsync(
            "bep.dept.manager",
            null,
            isActive: true,
            departmentId: DepartmentId,
            displayName: "BEP Dept Manager");
        await Database.AssignRoleAsync(managerId, SalesOperatorRole);
        await Database.UpsertMembershipAsync(managerId, DepartmentId, isPrimary: true, isManager: true);

        var managerPrincipal = new PrincipalContext(
            managerId,
            "bep.dept.manager",
            "BEP Dept Manager",
            DepartmentId,
            [SalesOperatorRole],
            [DepartmentId],
            IsActive: true,
            DepartmentMemberships: [new DepartmentMembership(DepartmentId, IsPrimary: true, IsManager: true)]);

        await WithServicesAsync(async services =>
        {
            var runtime = services.GetRequiredService<IBepRuntime>();
            var loaded = await runtime.GetInstanceAsync(instanceId, managerPrincipal);
            Assert.NotNull(loaded);
            Assert.Equal(instanceId, loaded!.InstanceId);

            var resumed = await runtime.ResumeAsync(instanceId, managerPrincipal);
            Assert.Equal("Succeeded", resumed.Status);
            Assert.Equal(OperatorId, resumed.PrincipalId);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_I04_AdminRoles_CanGetAndResume()
    {
        await RegisterOperationBepAsync();

        foreach (var adminRole in new[] { "bep_admin", "platform_admin" })
        {
            await Database.CreateRoleAsync(adminRole);
            var orderId = await CreateOrderAsync($"SO-I04-{adminRole}", "draft");
            var instanceId = await CreateInterruptedInstanceAsync(orderId);
            var adminId = Guid.NewGuid();
            var adminPrincipal = new PrincipalContext(
                adminId,
                $"bep.{adminRole}",
                adminRole,
                DepartmentId,
                [adminRole, SalesOperatorRole],
                [],
                IsActive: true,
                DepartmentMemberships: [new DepartmentMembership(DepartmentId, IsPrimary: true)]);

            await WithServicesAsync(async services =>
            {
                var runtime = services.GetRequiredService<IBepRuntime>();
                var loaded = await runtime.GetInstanceAsync(instanceId, adminPrincipal);
                Assert.NotNull(loaded);
                Assert.Equal(instanceId, loaded!.InstanceId);

                var resumed = await runtime.ResumeAsync(instanceId, adminPrincipal);
                Assert.Equal("Succeeded", resumed.Status);
                return true;
            });
        }
    }

    [PostgresFact]
    public async Task Bep_I05_ManagerResume_OperationExecutesAsCaller()
    {
        await RegisterOperationBepAsync();
        var instanceId = await CreateInterruptedInstanceAsync();

        await Database.CreateRoleAsync("bep_resume_manager_probe");
        var managerId = await Database.CreatePrincipalAsync(
            "bep.resume.manager",
            null,
            isActive: true,
            departmentId: DepartmentId,
            displayName: "BEP Resume Manager");
        await Database.AssignRoleAsync(managerId, SalesOperatorRole);
        await Database.UpsertMembershipAsync(managerId, DepartmentId, isPrimary: true, isManager: true);

        var managerPrincipal = new PrincipalContext(
            managerId,
            "bep.resume.manager",
            "BEP Resume Manager",
            DepartmentId,
            [SalesOperatorRole],
            [DepartmentId],
            IsActive: true,
            DepartmentMemberships: [new DepartmentMembership(DepartmentId, IsPrimary: true, IsManager: true)]);

        await WithServicesAsync(async services =>
        {
            var runtime = services.GetRequiredService<IBepRuntime>();
            var resumed = await runtime.ResumeAsync(instanceId, managerPrincipal);
            Assert.Equal("Succeeded", resumed.Status);
            Assert.Equal("Succeeded", resumed.Nodes.Single(node => node.NodeId == "n_op").Status);
            return true;
        });

        var executions = await Database.ListExecutionsAsync();
        var execution = Assert.Single(executions);
        Assert.Equal("Succeeded", execution.Status);
        Assert.Equal(managerId, execution.PrincipalId);

        var audits = await Database.ListAuditsAsync();
        var audit = Assert.Single(audits);
        Assert.Equal(execution.Id, audit.ExecutionId);
        Assert.Equal(managerId, audit.PrincipalId);
    }

    [PostgresFact]
    public async Task Bep_I09_Http_Unauthenticated401_Bootstrap403_BusinessPrincipalAuthorized()
    {
        await RegisterOperationBepAsync();
        var instanceId = await CreateInterruptedInstanceAsync();
        var getPath = $"/api/v1/runtime/bep-instances/{instanceId:D}";
        var resumePath = $"/api/v1/runtime/bep-instances/{instanceId:D}/resume";

        using (var unauthGet = await SendAsync(HttpMethod.Get, getPath, apiKey: null))
        {
            Assert.Equal(401, (int)unauthGet.StatusCode);
        }

        using (var unauthResume = await SendAsync(HttpMethod.Post, resumePath, apiKey: null))
        {
            Assert.Equal(401, (int)unauthResume.StatusCode);
        }

        using (var adminGet = await SendAsync(HttpMethod.Get, getPath, apiKey: DefaultApiKey))
        {
            await AssertErrorAsync(adminGet, 403, BootstrapForbiddenCode);
        }

        using (var adminResume = await SendAsync(HttpMethod.Post, resumePath, apiKey: DefaultApiKey))
        {
            await AssertErrorAsync(adminResume, 403, BootstrapForbiddenCode);
        }

        using (var outsiderGet = await SendAsync(HttpMethod.Get, getPath, apiKey: DeniedApiKey))
        {
            await AssertErrorAsync(outsiderGet, 403, BepRuntimeErrorCodes.Forbidden);
        }

        using (var outsiderResume = await SendAsync(HttpMethod.Post, resumePath, apiKey: DeniedApiKey))
        {
            await AssertErrorAsync(outsiderResume, 403, BepRuntimeErrorCodes.Forbidden);
        }

        using (var getBep = await SendAsync(HttpMethod.Get, getPath, apiKey: OperatorApiKey))
        {
            Assert.Equal(200, (int)getBep.StatusCode);
            var loaded = await ReadJsonAsync(getBep);
            Assert.Equal(instanceId, loaded.GetProperty("instance_id").GetGuid());
            Assert.Equal("Running", loaded.GetProperty("status").GetString());
        }

        using (var resumeBep = await SendAsync(HttpMethod.Post, resumePath, apiKey: OperatorApiKey))
        {
            Assert.Equal(200, (int)resumeBep.StatusCode);
            var resumed = await ReadJsonAsync(resumeBep);
            Assert.Equal("Succeeded", resumed.GetProperty("status").GetString());
        }
    }

    private sealed class DelayingOperationRuntime : IOperationRuntime
    {
        private readonly IOperationRuntime _inner;
        private readonly TimeSpan _delay;
        private readonly Action? _onStarted;

        public DelayingOperationRuntime(IOperationRuntime inner, TimeSpan delay, Action? onStarted = null)
        {
            _inner = inner;
            _delay = delay;
            _onStarted = onStarted;
        }

        public async Task<OperationExecutionResult> ExecuteAsync(
            OperationExecuteCommand command,
            CancellationToken cancellationToken = default)
        {
            _onStarted?.Invoke();
            await Task.Delay(_delay, cancellationToken).ConfigureAwait(false);
            return await _inner.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);
        }
    }
}
