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

public sealed class BepAcceptanceTests : OperationApiTestBase
{
    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static BepDefinitionDocument ParseBep(string json) =>
        JsonSerializer.Deserialize<BepDefinitionDocument>(json)
        ?? throw new InvalidOperationException("BEP JSON could not be deserialized.");

    private static string ReadBusinessStatus(string dataJson)
    {
        using var document = JsonDocument.Parse(dataJson);
        return document.RootElement.GetProperty("business_status").GetString()!;
    }

    private PrincipalContext OperatorPrincipal() => new(
        OperatorId,
        "sales.operator",
        "Sales Operator",
        DepartmentId,
        [SalesOperatorRole],
        [],
        IsActive: true,
        DepartmentMemberships: [new DepartmentMembership(DepartmentId, IsPrimary: true)]);

    private async Task<T> WithBepServicesAsync<T>(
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

    private async Task RegisterAndPublishBepAsync(IServiceProvider services, string bepId, string definitionJson)
    {
        var repository = services.GetRequiredService<IBepDefinitionRepository>();
        var document = ParseBep(definitionJson);
        await repository.RegisterDraftAsync(SalesDemoApplication, document, DefaultOperatorId);
        await repository.PublishAsync(SalesDemoApplication, bepId, 1, DefaultOperatorId);
    }

    private async Task<BepInstanceResult> StartBepAsync(
        IServiceProvider services,
        string bepId,
        string? inputJson = null,
        string? contextJson = null,
        int? maxDurationSeconds = null,
        int? maxNodes = null,
        CancellationToken cancellationToken = default,
        Guid? operationExecutionId = null)
    {
        var runtime = services.GetRequiredService<IBepRuntime>();
        var command = new BepStartCommand(
            SalesDemoApplication,
            bepId,
            null,
            inputJson is null ? null : ParseJson(inputJson),
            contextJson is null ? null : ParseJson(contextJson),
            OperatorPrincipal(),
            Guid.NewGuid().ToString("N"),
            null,
            maxDurationSeconds,
            maxNodes,
            operationExecutionId);
        return await runtime.StartAsync(command, cancellationToken);
    }

    private async Task ExecuteSqlAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private async Task<T?> QueryScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await Database.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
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

    private const string OperationOnlyBep = """
        {
          "bep_id": "bep_operation_only",
          "version": 1,
          "name": "operation only",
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

    [PostgresFact]
    public async Task Bep_StartWithOperationExecutionId_IsIdempotentAcrossRepeatedDelivery()
    {
        const string bepId = "bep_operation_execution_idempotent";
        const string definition = """
            {
              "bep_id": "bep_operation_execution_idempotent",
              "version": 1,
              "name": "operation execution idempotency",
              "nodes": [
                {
                  "node_id": "n_compute",
                  "type": "compute",
                  "config": {
                    "assignments": [
                      { "name": "result", "expression": { "kind": "literal", "value": 7 } }
                    ]
                  }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [ { "from": "n_compute", "to": "n_end" } ]
            }
            """;

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, bepId, definition);
            var operationExecutionId = Guid.NewGuid();

            var first = await StartBepAsync(
                services,
                bepId,
                operationExecutionId: operationExecutionId);
            var second = await StartBepAsync(
                services,
                bepId,
                operationExecutionId: operationExecutionId);

            Assert.Equal(first.InstanceId, second.InstanceId);
            Assert.Equal(first.BepVersion, second.BepVersion);
            var count = await QueryScalarAsync<long>(
                "SELECT COUNT(*) FROM operation.bep_instance WHERE operation_execution_id = @operation_execution_id",
                ("operation_execution_id", operationExecutionId));
            Assert.Equal(1L, count);

            var store = services.GetRequiredService<IBepExecutionStore>();
            var stored = await store.GetInstanceByOperationExecutionIdAsync(operationExecutionId);
            Assert.NotNull(stored);
            Assert.Equal(first.InstanceId, stored!.Id);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_Definition_RegisterPublishGet_AndDuplicatePublishConflict()
    {
        var definitionJson = """
            {
              "bep_id": "bep_definition_roundtrip",
              "version": 1,
              "name": "definition roundtrip",
              "nodes": [
                {
                  "node_id": "n_compute",
                  "type": "compute",
                  "config": { "assignments": [ { "name": "x", "expression": { "kind": "literal", "value": 1 } } ] }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [ { "from": "n_compute", "to": "n_end" } ]
            }
            """;

        await WithBepServicesAsync(async services =>
        {
            var repository = services.GetRequiredService<IBepDefinitionRepository>();
            var document = ParseBep(definitionJson);

            var draft = await repository.RegisterDraftAsync(SalesDemoApplication, document, DefaultOperatorId);
            Assert.Equal(1, draft.Version);
            Assert.Equal("draft", draft.Status);
            Assert.StartsWith("sha256:", draft.ContentHash);
            Assert.Null(await repository.GetPublishedAsync(SalesDemoApplication, "bep_definition_roundtrip", null));

            var published = await repository.PublishAsync(
                SalesDemoApplication,
                "bep_definition_roundtrip",
                1,
                DefaultOperatorId);
            Assert.Equal("published", published.Status);
            Assert.NotNull(published.PublishedAt);

            var loaded = await repository.GetPublishedAsync(SalesDemoApplication, "bep_definition_roundtrip", null);
            Assert.NotNull(loaded);
            Assert.Equal(1, loaded!.Version);
            Assert.Equal("published", loaded.Status);
            Assert.Equal("bep_definition_roundtrip", loaded.Document!.BepId);

            var conflict = await Assert.ThrowsAsync<OperationException>(() => repository.PublishAsync(
                SalesDemoApplication,
                "bep_definition_roundtrip",
                1,
                DefaultOperatorId));
            Assert.Equal(409, conflict.HttpStatusCode);
            Assert.Equal(BepRuntimeErrorCodes.PublishConflict, conflict.Code);

            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_Publish_ShouldRejectInvalidGraphsWithDiagnostics()
    {
        var invalidDefinitions = new (string BepId, string ExpectedCode, string Json)[]
        {
            ("bep_invalid_cycle", BepErrorCodes.CycleNotAllowed, """
                {
                  "bep_id": "bep_invalid_cycle",
                  "version": 1,
                  "name": "cycle",
                  "nodes": [
                    { "node_id": "n_a", "type": "compute", "config": { "assignments": [ { "name": "x", "expression": { "kind": "literal", "value": 1 } } ] } },
                    { "node_id": "n_b", "type": "compute", "config": { "assignments": [ { "name": "y", "expression": { "kind": "literal", "value": 1 } } ] } },
                    { "node_id": "n_end", "type": "end" }
                  ],
                  "edges": [
                    { "from": "n_a", "to": "n_b" },
                    { "from": "n_b", "to": "n_a" },
                    { "from": "n_b", "to": "n_end" }
                  ]
                }
                """),
            ("bep_invalid_dangling", BepErrorCodes.DanglingEdge, """
                {
                  "bep_id": "bep_invalid_dangling",
                  "version": 1,
                  "name": "dangling",
                  "nodes": [ { "node_id": "n_end", "type": "end" } ],
                  "edges": [ { "from": "n_end", "to": "n_missing" } ]
                }
                """),
            ("bep_invalid_duplicate", BepErrorCodes.DuplicateNodeId, """
                {
                  "bep_id": "bep_invalid_duplicate",
                  "version": 1,
                  "name": "duplicate",
                  "nodes": [
                    { "node_id": "n_end", "type": "end" },
                    { "node_id": "n_end", "type": "end" }
                  ],
                  "edges": []
                }
                """),
            ("bep_invalid_unreachable", BepErrorCodes.UnreachableNode, """
                {
                  "bep_id": "bep_invalid_unreachable",
                  "version": 1,
                  "name": "unreachable",
                  "nodes": [
                    { "node_id": "n_start", "type": "end" },
                    { "node_id": "n_orphan_a", "type": "parallel" },
                    { "node_id": "n_orphan_b", "type": "parallel" }
                  ],
                  "edges": [
                    { "from": "n_orphan_a", "to": "n_orphan_b" },
                    { "from": "n_orphan_b", "to": "n_orphan_a" }
                  ]
                }
                """)
        };

        await WithBepServicesAsync(async services =>
        {
            var repository = services.GetRequiredService<IBepDefinitionRepository>();
            foreach (var (bepId, expectedCode, json) in invalidDefinitions)
            {
                await repository.RegisterDraftAsync(SalesDemoApplication, ParseBep(json), DefaultOperatorId);
                var exception = await Assert.ThrowsAsync<OperationException>(() => repository.PublishAsync(
                    SalesDemoApplication,
                    bepId,
                    1,
                    DefaultOperatorId));
                Assert.Equal(422, exception.HttpStatusCode);
                Assert.Equal(BepErrorCodes.InvalidDefinition, exception.Code);
                Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Code == expectedCode);
                Assert.Null(await repository.GetPublishedAsync(SalesDemoApplication, bepId, null));
            }

            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_Publish_ShouldRejectPortTypeMismatchAndMissingJoinPolicy()
    {
        var typeMismatch = """
            {
              "bep_id": "bep_port_type_mismatch",
              "version": 1,
              "name": "port mismatch",
              "nodes": [
                {
                  "node_id": "n_read",
                  "type": "read",
                  "outputs": [ { "name": "order", "type": "string" } ],
                  "config": { "entity_id": "sales_order" }
                },
                {
                  "node_id": "n_end",
                  "type": "end",
                  "inputs": [ { "name": "result", "type": "object" } ]
                }
              ],
              "edges": [
                { "from": "n_read", "to": "n_end", "from_port": "order", "to_port": "result" }
              ]
            }
            """;
        var missingJoinPolicy = """
            {
              "bep_id": "bep_join_policy_missing",
              "version": 1,
              "name": "join policy missing",
              "nodes": [
                { "node_id": "n_join", "type": "join" },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [ { "from": "n_join", "to": "n_end" } ]
            }
            """;

        await WithBepServicesAsync(async services =>
        {
            var repository = services.GetRequiredService<IBepDefinitionRepository>();
            await repository.RegisterDraftAsync(SalesDemoApplication, ParseBep(typeMismatch), DefaultOperatorId);
            var mismatch = await Assert.ThrowsAsync<OperationException>(() => repository.PublishAsync(
                SalesDemoApplication,
                "bep_port_type_mismatch",
                1,
                DefaultOperatorId));
            Assert.Equal(422, mismatch.HttpStatusCode);
            Assert.Contains(mismatch.Diagnostics, diagnostic => diagnostic.Code == BepErrorCodes.PortTypeMismatch);

            await repository.RegisterDraftAsync(SalesDemoApplication, ParseBep(missingJoinPolicy), DefaultOperatorId);
            var missingPolicy = await Assert.ThrowsAsync<OperationException>(() => repository.PublishAsync(
                SalesDemoApplication,
                "bep_join_policy_missing",
                1,
                DefaultOperatorId));
            Assert.Equal(422, missingPolicy.HttpStatusCode);
            Assert.Contains(missingPolicy.Diagnostics, diagnostic => diagnostic.Code == BepErrorCodes.JoinPolicyRequired);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_DagExecutionOrder_ShouldBeDeterministicAndReproducible()
    {
        var definitionJson = """
            {
              "bep_id": "bep_deterministic_order",
              "version": 1,
              "name": "deterministic order",
              "nodes": [
                { "node_id": "n_start", "type": "compute", "config": { "assignments": [ { "name": "x", "expression": { "kind": "literal", "value": 1 } } ] } },
                { "node_id": "n_split", "type": "parallel" },
                { "node_id": "n_b", "type": "compute", "config": { "assignments": [ { "name": "b", "expression": { "kind": "literal", "value": 2 } } ] } },
                { "node_id": "n_a", "type": "compute", "config": { "assignments": [ { "name": "a", "expression": { "kind": "literal", "value": 3 } } ] } },
                { "node_id": "n_join", "type": "join", "join_policy": "all" },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_start", "to": "n_split" },
                { "from": "n_split", "to": "n_b" },
                { "from": "n_split", "to": "n_a" },
                { "from": "n_b", "to": "n_join" },
                { "from": "n_a", "to": "n_join" },
                { "from": "n_join", "to": "n_end" }
              ]
            }
            """;

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_deterministic_order", definitionJson);
            var expectedOrder = new[] { "n_start", "n_split", "n_a", "n_b", "n_join", "n_end" };

            var first = await StartBepAsync(services, "bep_deterministic_order");
            var second = await StartBepAsync(services, "bep_deterministic_order");

            Assert.Equal("Succeeded", first.Status);
            Assert.Equal("Succeeded", second.Status);
            Assert.Equal(expectedOrder, first.Nodes.Select(node => node.NodeId).ToArray());
            Assert.Equal(expectedOrder, second.Nodes.Select(node => node.NodeId).ToArray());
            Assert.All(first.Nodes, node => Assert.Equal("Succeeded", node.Status));
            var parallelInput = first.Nodes.Single(node => node.NodeId == "n_split").Input!.Value;
            Assert.Equal(2, parallelInput.GetProperty("branches").GetArrayLength());
            var joinInput = first.Nodes.Single(node => node.NodeId == "n_join").Input!.Value;
            Assert.Equal("all", joinInput.GetProperty("join_policy").GetString());
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_Decision_ShouldOnlyFollowDeclaredMatchingEdge()
    {
        var definitionJson = """
            {
              "bep_id": "bep_decision_branch",
              "version": 1,
              "name": "decision branch",
              "nodes": [
                {
                  "node_id": "n_decision",
                  "type": "decision",
                  "config": { "condition": { "kind": "literal", "value": true } }
                },
                { "node_id": "n_yes", "type": "end" },
                { "node_id": "n_no", "type": "end" }
              ],
              "edges": [
                {
                  "from": "n_decision",
                  "to": "n_yes",
                  "when": { "kind": "literal", "value": true }
                },
                {
                  "from": "n_decision",
                  "to": "n_no",
                  "when": { "kind": "literal", "value": false }
                }
              ]
            }
            """;

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_decision_branch", definitionJson);
            var result = await StartBepAsync(services, "bep_decision_branch");

            Assert.Equal("Succeeded", result.Status);
            Assert.Equal("Succeeded", result.Nodes.Single(node => node.NodeId == "n_decision").Status);
            Assert.Equal("Succeeded", result.Nodes.Single(node => node.NodeId == "n_yes").Status);
            Assert.Equal("Skipped", result.Nodes.Single(node => node.NodeId == "n_no").Status);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_Decision_NoMatchingEdge_ShouldFailWithStableCode()
    {
        var definitionJson = """
            {
              "bep_id": "bep_decision_no_match",
              "version": 1,
              "name": "decision no match",
              "nodes": [
                {
                  "node_id": "n_decision",
                  "type": "decision",
                  "config": { "condition": { "kind": "literal", "value": true } }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                {
                  "from": "n_decision",
                  "to": "n_end",
                  "when": { "kind": "literal", "value": false }
                }
              ]
            }
            """;

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_decision_no_match", definitionJson);
            var result = await StartBepAsync(services, "bep_decision_no_match");

            Assert.Equal("Failed", result.Status);
            Assert.Equal(BepRuntimeErrorCodes.DecisionNoMatch, result.Error!.Code);
            Assert.Equal("Failed", result.Nodes.Single(node => node.NodeId == "n_decision").Status);
            Assert.Equal(BepRuntimeErrorCodes.DecisionNoMatch, result.Nodes.Single(node => node.NodeId == "n_decision").ErrorCode);
            Assert.Equal("Skipped", result.Nodes.Single(node => node.NodeId == "n_end").Status);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_ParallelJoin_AllPolicy_ShouldPropagateBranchFailure()
    {
        var successDefinition = """
            {
              "bep_id": "bep_parallel_all_success",
              "version": 1,
              "name": "parallel all success",
              "nodes": [
                { "node_id": "n_split", "type": "parallel" },
                { "node_id": "n_a", "type": "compute", "config": { "assignments": [ { "name": "a", "expression": { "kind": "literal", "value": 1 } } ] } },
                { "node_id": "n_b", "type": "compute", "config": { "assignments": [ { "name": "b", "expression": { "kind": "literal", "value": 2 } } ] } },
                { "node_id": "n_join", "type": "join", "join_policy": "all" },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_split", "to": "n_a" },
                { "from": "n_split", "to": "n_b" },
                { "from": "n_a", "to": "n_join" },
                { "from": "n_b", "to": "n_join" },
                { "from": "n_join", "to": "n_end" }
              ]
            }
            """;
        var failureDefinition = """
            {
              "bep_id": "bep_parallel_all_failure",
              "version": 1,
              "name": "parallel all failure",
              "nodes": [
                { "node_id": "n_split", "type": "parallel" },
                {
                  "node_id": "n_a",
                  "type": "compute",
                  "config": {
                    "assignments": [
                      {
                        "name": "boom",
                        "expression": {
                          "kind": "binary",
                          "op": "div",
                          "left": { "kind": "literal", "value": 1 },
                          "right": { "kind": "literal", "value": 0 }
                        }
                      }
                    ]
                  }
                },
                { "node_id": "n_a_after", "type": "compute", "config": { "assignments": [ { "name": "x", "expression": { "kind": "literal", "value": 4 } } ] } },
                { "node_id": "n_b", "type": "compute", "config": { "assignments": [ { "name": "b", "expression": { "kind": "literal", "value": 2 } } ] } },
                { "node_id": "n_join", "type": "join", "join_policy": "all" },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_split", "to": "n_a" },
                { "from": "n_split", "to": "n_b" },
                { "from": "n_a", "to": "n_a_after" },
                { "from": "n_a_after", "to": "n_join" },
                { "from": "n_b", "to": "n_join" },
                { "from": "n_join", "to": "n_end" }
              ]
            }
            """;

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_parallel_all_success", successDefinition);
            await RegisterAndPublishBepAsync(services, "bep_parallel_all_failure", failureDefinition);

            var success = await StartBepAsync(services, "bep_parallel_all_success");
            Assert.Equal("Succeeded", success.Status);
            Assert.All(success.Nodes, node => Assert.Equal("Succeeded", node.Status));
            var joinOutput = success.Nodes.Single(node => node.NodeId == "n_join").Output!.Value;
            Assert.Equal(2, joinOutput.GetProperty("sources").EnumerateObject().Count());

            var failure = await StartBepAsync(services, "bep_parallel_all_failure");
            Assert.Equal("Failed", failure.Status);
            Assert.Equal(BepRuntimeErrorCodes.JoinFailed, failure.Error!.Code);
            Assert.Equal("Failed", failure.Nodes.Single(node => node.NodeId == "n_a").Status);
            Assert.Equal("Skipped", failure.Nodes.Single(node => node.NodeId == "n_a_after").Status);
            Assert.Equal("Succeeded", failure.Nodes.Single(node => node.NodeId == "n_b").Status);
            Assert.Equal("Failed", failure.Nodes.Single(node => node.NodeId == "n_join").Status);
            Assert.Equal(BepRuntimeErrorCodes.JoinFailed, failure.Nodes.Single(node => node.NodeId == "n_join").ErrorCode);
            Assert.Equal("Skipped", failure.Nodes.Single(node => node.NodeId == "n_end").Status);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_ParallelJoin_AnyPolicy_ShouldSucceedWithOneBranchAndFailWhenAllFail()
    {
        var oneFailsDefinition = """
            {
              "bep_id": "bep_parallel_any_one_ok",
              "version": 1,
              "name": "parallel any one ok",
              "nodes": [
                { "node_id": "n_split", "type": "parallel" },
                {
                  "node_id": "n_a",
                  "type": "compute",
                  "config": {
                    "assignments": [
                      {
                        "name": "boom",
                        "expression": {
                          "kind": "binary",
                          "op": "div",
                          "left": { "kind": "literal", "value": 1 },
                          "right": { "kind": "literal", "value": 0 }
                        }
                      }
                    ]
                  }
                },
                { "node_id": "n_a_after", "type": "compute", "config": { "assignments": [ { "name": "x", "expression": { "kind": "literal", "value": 4 } } ] } },
                { "node_id": "n_b", "type": "compute", "config": { "assignments": [ { "name": "b", "expression": { "kind": "literal", "value": 2 } } ] } },
                { "node_id": "n_join", "type": "join", "join_policy": "any" },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_split", "to": "n_a" },
                { "from": "n_split", "to": "n_b" },
                { "from": "n_a", "to": "n_a_after" },
                { "from": "n_a_after", "to": "n_join" },
                { "from": "n_b", "to": "n_join" },
                { "from": "n_join", "to": "n_end" }
              ]
            }
            """;
        var allFailDefinition = """
            {
              "bep_id": "bep_parallel_any_all_fail",
              "version": 1,
              "name": "parallel any all fail",
              "nodes": [
                { "node_id": "n_split", "type": "parallel" },
                {
                  "node_id": "n_a",
                  "type": "compute",
                  "config": {
                    "assignments": [
                      {
                        "name": "boom_a",
                        "expression": {
                          "kind": "binary",
                          "op": "div",
                          "left": { "kind": "literal", "value": 1 },
                          "right": { "kind": "literal", "value": 0 }
                        }
                      }
                    ]
                  }
                },
                {
                  "node_id": "n_b",
                  "type": "compute",
                  "config": {
                    "assignments": [
                      {
                        "name": "boom_b",
                        "expression": {
                          "kind": "binary",
                          "op": "div",
                          "left": { "kind": "literal", "value": 1 },
                          "right": { "kind": "literal", "value": 0 }
                        }
                      }
                    ]
                  }
                },
                { "node_id": "n_join", "type": "join", "join_policy": "any" },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_split", "to": "n_a" },
                { "from": "n_split", "to": "n_b" },
                { "from": "n_a", "to": "n_join" },
                { "from": "n_b", "to": "n_join" },
                { "from": "n_join", "to": "n_end" }
              ]
            }
            """;

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_parallel_any_one_ok", oneFailsDefinition);
            await RegisterAndPublishBepAsync(services, "bep_parallel_any_all_fail", allFailDefinition);

            var oneOk = await StartBepAsync(services, "bep_parallel_any_one_ok");
            Assert.Equal("Succeeded", oneOk.Status);
            Assert.Equal("Failed", oneOk.Nodes.Single(node => node.NodeId == "n_a").Status);
            Assert.Equal("Skipped", oneOk.Nodes.Single(node => node.NodeId == "n_a_after").Status);
            Assert.Equal("Succeeded", oneOk.Nodes.Single(node => node.NodeId == "n_b").Status);
            Assert.Equal("Succeeded", oneOk.Nodes.Single(node => node.NodeId == "n_join").Status);
            Assert.Equal("Succeeded", oneOk.Nodes.Single(node => node.NodeId == "n_end").Status);

            var allFail = await StartBepAsync(services, "bep_parallel_any_all_fail");
            Assert.Equal("Failed", allFail.Status);
            Assert.Equal(BepRuntimeErrorCodes.JoinFailed, allFail.Error!.Code);
            Assert.Equal("Failed", allFail.Nodes.Single(node => node.NodeId == "n_join").Status);
            Assert.Equal("Skipped", allFail.Nodes.Single(node => node.NodeId == "n_end").Status);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_FailedNode_ShouldStopInstanceWithAccurateStateAndSkippedRemainder()
    {
        var definitionJson = """
            {
              "bep_id": "bep_node_failure",
              "version": 1,
              "name": "node failure",
              "nodes": [
                { "node_id": "n_a", "type": "compute", "config": { "assignments": [ { "name": "x", "expression": { "kind": "literal", "value": 1 } } ] } },
                {
                  "node_id": "n_b",
                  "type": "compute",
                  "config": {
                    "assignments": [
                      {
                        "name": "boom",
                        "expression": {
                          "kind": "binary",
                          "op": "div",
                          "left": { "kind": "literal", "value": 1 },
                          "right": { "kind": "literal", "value": 0 }
                        }
                      }
                    ]
                  }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_a", "to": "n_b" },
                { "from": "n_b", "to": "n_end" }
              ]
            }
            """;

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_node_failure", definitionJson);
            var result = await StartBepAsync(services, "bep_node_failure");

            Assert.Equal("Failed", result.Status);
            Assert.Equal(BepRuntimeErrorCodes.ComputeFailed, result.Error!.Code);
            Assert.Equal("Succeeded", result.Nodes.Single(node => node.NodeId == "n_a").Status);
            Assert.Equal("Failed", result.Nodes.Single(node => node.NodeId == "n_b").Status);
            Assert.Equal(BepRuntimeErrorCodes.ComputeFailed, result.Nodes.Single(node => node.NodeId == "n_b").ErrorCode);
            Assert.Equal("Skipped", result.Nodes.Single(node => node.NodeId == "n_end").Status);

            var runtime = services.GetRequiredService<IBepRuntime>();
            var resumed = await runtime.ResumeAsync(result.InstanceId, OperatorPrincipal());
            Assert.Equal("Failed", resumed.Status);
            Assert.Equal("Succeeded", resumed.Nodes.Single(node => node.NodeId == "n_a").Status);
            Assert.Equal(1, resumed.Nodes.Single(node => node.NodeId == "n_a").Attempt);
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_ReadComputeDecisionOperationEnd_ShouldExecuteFullFlow()
    {
        var definitionJson = """
            {
              "bep_id": "bep_full_flow",
              "version": 1,
              "name": "full flow",
              "nodes": [
                {
                  "node_id": "n_read_order",
                  "type": "read",
                  "outputs": [ { "name": "order", "type": "object" } ],
                  "config": {
                    "entity_id": "sales_order",
                    "record_id": { "kind": "context_ref", "name": "target_record_id" }
                  }
                },
                {
                  "node_id": "n_compute",
                  "type": "compute",
                  "config": { "assignments": [ { "name": "ready", "expression": { "kind": "literal", "value": true } } ] }
                },
                {
                  "node_id": "n_decision",
                  "type": "decision",
                  "config": { "condition": { "kind": "field_ref", "field": "ready" } }
                },
                {
                  "node_id": "n_submit_order",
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
                { "from": "n_read_order", "to": "n_compute" },
                { "from": "n_compute", "to": "n_decision" },
                { "from": "n_decision", "to": "n_submit_order", "when": { "kind": "literal", "value": true } },
                { "from": "n_submit_order", "to": "n_end" }
              ],
              "output_mapping": {
                "business_status": { "kind": "field_ref", "field": "business_status" }
              }
            }
            """;
        var contextJson = $$"""
            { "target_record_id": "{{OrderId:D}}", "expected_version": 1 }
            """;

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_full_flow", definitionJson);
            var result = await StartBepAsync(services, "bep_full_flow", contextJson: contextJson);

            Assert.Equal("Succeeded", result.Status);
            Assert.All(result.Nodes, node => Assert.Equal("Succeeded", node.Status));
            Assert.Equal("submitted", result.Output!.Value.GetProperty("business_status").GetString());

            var readNode = result.Nodes.Single(node => node.NodeId == "n_read_order");
            Assert.Equal("SO-001", readNode.Output!.Value.GetProperty("data").GetProperty("order_no").GetString());
            var computeNode = result.Nodes.Single(node => node.NodeId == "n_compute");
            Assert.True(computeNode.Output!.Value.GetProperty("ready").GetBoolean());
            var operationNode = result.Nodes.Single(node => node.NodeId == "n_submit_order");
            Assert.Equal(OrderId.ToString("D"), operationNode.Input!.Value.GetProperty("target_record_id").GetString());
            Assert.Equal(
                $"bep:{result.InstanceId:D}:n_submit_order",
                operationNode.Input!.Value.GetProperty("idempotency_key").GetString());

            var record = await Database.GetRecordStateAsync(OrderId);
            Assert.NotNull(record);
            Assert.Equal(2, record!.Version);
            Assert.Equal("submitted", ReadBusinessStatus(record.DataJson));
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_OperationNode_Rejected_ShouldRejectInstanceAndStop()
    {
        var definitionJson = """
            {
              "bep_id": "bep_operation_rejected",
              "version": 1,
              "name": "operation rejected",
              "nodes": [
                {
                  "node_id": "n_op",
                  "type": "operation",
                  "config": {
                    "operation_id": "submit_sales_order",
                    "operation_version": 1,
                    "input_mapping": { "confirm": { "kind": "literal", "value": false } }
                  }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [ { "from": "n_op", "to": "n_end" } ]
            }
            """;
        var contextJson = $$"""
            { "target_record_id": "{{OrderId:D}}", "expected_version": 1 }
            """;

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_operation_rejected", definitionJson);
            var result = await StartBepAsync(services, "bep_operation_rejected", contextJson: contextJson);

            Assert.Equal("Rejected", result.Status);
            Assert.Equal(OperationErrorCodes.PreconditionFailed, result.Error!.Code);
            Assert.Equal("Failed", result.Nodes.Single(node => node.NodeId == "n_op").Status);
            Assert.Equal(OperationErrorCodes.PreconditionFailed, result.Nodes.Single(node => node.NodeId == "n_op").ErrorCode);
            Assert.Equal("Skipped", result.Nodes.Single(node => node.NodeId == "n_end").Status);

            var record = await Database.GetRecordStateAsync(OrderId);
            Assert.NotNull(record);
            Assert.Equal(1, record!.Version);
            Assert.Equal("draft", ReadBusinessStatus(record.DataJson));
            return true;
        });
    }

    [PostgresFact]
    public async Task Bep_OperationNode_Resume_ShouldReuseIdempotencyKeyWithoutDuplicateSideEffects()
    {
        var contextJson = $$"""
            { "target_record_id": "{{OrderId:D}}", "expected_version": 1 }
            """;

        var instanceId = await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_operation_only", OperationOnlyBep);
            var result = await StartBepAsync(services, "bep_operation_only", contextJson: contextJson);
            Assert.Equal("Succeeded", result.Status);
            Assert.Equal(1, await Database.CountExecutionAsync());
            Assert.Equal(1, await Database.CountIdempotencyAsync());
            Assert.Equal(1, await Database.CountAuditAsync());
            Assert.Equal(1, await Database.CountOutboxAsync());
            return result.InstanceId;
        });

        var submitted = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(submitted);
        Assert.Equal(2, submitted!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(submitted.DataJson));

        // Simulate a process crash after the operation side effect committed but before the
        // operation node checkpoint was persisted as Succeeded.
        await ExecuteSqlAsync(
            """
            UPDATE operation.bep_instance
            SET status = 'Running',
                completed_at = NULL,
                output = NULL,
                error_code = NULL,
                error_message = NULL,
                context = context - 'n_op'
            WHERE id = @id
            """,
            ("id", instanceId));
        await ExecuteSqlAsync(
            """
            UPDATE operation.bep_node_execution
            SET status = 'Running',
                attempt = 1,
                output = NULL,
                error_code = NULL,
                error_message = NULL,
                completed_at = NULL
            WHERE instance_id = @instance_id
              AND node_id = 'n_op'
            """,
            ("instance_id", instanceId));
        await ExecuteSqlAsync(
            """
            UPDATE operation.bep_node_execution
            SET status = 'Pending',
                attempt = 0,
                started_at = NULL,
                completed_at = NULL,
                output = NULL,
                error_code = NULL,
                error_message = NULL
            WHERE instance_id = @instance_id
              AND node_id = 'n_end'
            """,
            ("instance_id", instanceId));

        var resumed = await WithBepServicesAsync(async services =>
        {
            var runtime = services.GetRequiredService<IBepRuntime>();
            return await runtime.ResumeAsync(instanceId, OperatorPrincipal());
        });

        Assert.Equal("Succeeded", resumed.Status);
        Assert.Equal("Succeeded", resumed.Nodes.Single(node => node.NodeId == "n_op").Status);
        Assert.Equal("Succeeded", resumed.Nodes.Single(node => node.NodeId == "n_end").Status);
        Assert.Equal(2, resumed.Nodes.Single(node => node.NodeId == "n_op").Attempt);

        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
        var afterResume = await Database.GetRecordStateAsync(OrderId);
        Assert.NotNull(afterResume);
        Assert.Equal(2, afterResume!.Version);
        Assert.Equal("submitted", ReadBusinessStatus(afterResume.DataJson));
    }

    [PostgresFact]
    public async Task Bep_ProcessTermination_ResumeShouldSkipCompletedNodesAndContinue()
    {
        var definitionJson = """
            {
              "bep_id": "bep_crash_resume",
              "version": 1,
              "name": "crash resume",
              "nodes": [
                { "node_id": "n_prepare", "type": "compute", "config": { "assignments": [ { "name": "prepared", "expression": { "kind": "literal", "value": true } } ] } },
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
                { "from": "n_prepare", "to": "n_op" },
                { "from": "n_op", "to": "n_end" }
              ]
            }
            """;
        var contextJson = $$"""
            { "target_record_id": "{{OrderId:D}}", "expected_version": 1 }
            """;

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_crash_resume", definitionJson);
            return true;
        });

        var instanceId = Guid.Empty;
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
            var startTask = runtime.StartAsync(
                new BepStartCommand(
                    SalesDemoApplication,
                    "bep_crash_resume",
                    null,
                    null,
                    ParseJson(contextJson),
                    OperatorPrincipal(),
                    Guid.NewGuid().ToString("N")),
                cancellation.Token);
            await operationStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startTask);

            instanceId = await QueryScalarAsync<Guid>(
                "SELECT id FROM operation.bep_instance WHERE bep_id = @bep_id ORDER BY created_at DESC LIMIT 1",
                ("bep_id", "bep_crash_resume"));
            Assert.NotEqual(Guid.Empty, instanceId);
        }
        finally
        {
            await slowFactory.DisposeAsync();
        }

        var interrupted = await WithBepServicesAsync(async services =>
        {
            var runtime = services.GetRequiredService<IBepRuntime>();
            return await runtime.GetInstanceAsync(instanceId, OperatorPrincipal());
        });
        Assert.NotNull(interrupted);
        Assert.Equal("Running", interrupted!.Status);
        Assert.Equal("Succeeded", interrupted.Nodes.Single(node => node.NodeId == "n_prepare").Status);
        Assert.Equal(1, interrupted.Nodes.Single(node => node.NodeId == "n_prepare").Attempt);
        Assert.Equal("Running", interrupted.Nodes.Single(node => node.NodeId == "n_op").Status);

        var resumed = await WithBepServicesAsync(async services =>
        {
            var runtime = services.GetRequiredService<IBepRuntime>();
            return await runtime.ResumeAsync(instanceId, OperatorPrincipal());
        });
        Assert.Equal("Succeeded", resumed.Status);
        Assert.Equal("Succeeded", resumed.Nodes.Single(node => node.NodeId == "n_prepare").Status);
        Assert.Equal(1, resumed.Nodes.Single(node => node.NodeId == "n_prepare").Attempt);
        Assert.Equal("Succeeded", resumed.Nodes.Single(node => node.NodeId == "n_op").Status);
        Assert.Equal(2, resumed.Nodes.Single(node => node.NodeId == "n_op").Attempt);
        Assert.Equal("Succeeded", resumed.Nodes.Single(node => node.NodeId == "n_end").Status);
        Assert.Equal("submitted", ReadBusinessStatus((await Database.GetRecordStateAsync(OrderId))!.DataJson));
    }

    [PostgresFact]
    public async Task Bep_NodeTimeout_And_GlobalBudget_ShouldFailWithStableCodes()
    {
        var timeoutDefinition = """
            {
              "bep_id": "bep_node_timeout",
              "version": 1,
              "name": "node timeout",
              "nodes": [
                {
                  "node_id": "n_op",
                  "type": "operation",
                  "timeout_seconds": 1,
                  "config": {
                    "operation_id": "submit_sales_order",
                    "operation_version": 1,
                    "input_mapping": { "confirm": { "kind": "literal", "value": true } }
                  }
                },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [ { "from": "n_op", "to": "n_end" } ]
            }
            """;
        var budgetDefinition = """
            {
              "bep_id": "bep_budget_exceeded",
              "version": 1,
              "name": "budget exceeded",
              "nodes": [
                { "node_id": "n_a", "type": "compute", "config": { "assignments": [ { "name": "a", "expression": { "kind": "literal", "value": 1 } } ] } },
                { "node_id": "n_b", "type": "compute", "config": { "assignments": [ { "name": "b", "expression": { "kind": "literal", "value": 2 } } ] } },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [
                { "from": "n_a", "to": "n_b" },
                { "from": "n_b", "to": "n_end" }
              ]
            }
            """;
        var contextJson = $$"""
            { "target_record_id": "{{OrderId:D}}", "expected_version": 1 }
            """;

        await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_node_timeout", timeoutDefinition);
            await RegisterAndPublishBepAsync(services, "bep_budget_exceeded", budgetDefinition);
            return true;
        });

        var timeoutResult = await WithBepServicesAsync(
            async services => await StartBepAsync(services, "bep_node_timeout", contextJson: contextJson),
            services => UseDelayingOperationRuntime(services, TimeSpan.FromSeconds(3)));
        Assert.Equal("Failed", timeoutResult.Status);
        Assert.Equal(BepRuntimeErrorCodes.NodeTimeout, timeoutResult.Error!.Code);
        Assert.Equal("Failed", timeoutResult.Nodes.Single(node => node.NodeId == "n_op").Status);
        Assert.Equal(BepRuntimeErrorCodes.NodeTimeout, timeoutResult.Nodes.Single(node => node.NodeId == "n_op").ErrorCode);
        Assert.Equal("Skipped", timeoutResult.Nodes.Single(node => node.NodeId == "n_end").Status);

        var durationBudgetResult = await WithBepServicesAsync(
            async services => await StartBepAsync(
                services,
                "bep_node_timeout",
                contextJson: contextJson,
                maxDurationSeconds: 1),
            services => UseDelayingOperationRuntime(services, TimeSpan.FromSeconds(3)));
        Assert.Equal("Failed", durationBudgetResult.Status);
        Assert.Equal(BepRuntimeErrorCodes.BudgetExceeded, durationBudgetResult.Error!.Code);
        Assert.Equal(BepRuntimeErrorCodes.BudgetExceeded, durationBudgetResult.Nodes.Single(node => node.NodeId == "n_op").ErrorCode);
        Assert.Equal("Skipped", durationBudgetResult.Nodes.Single(node => node.NodeId == "n_end").Status);

        var budgetResult = await WithBepServicesAsync(
            async services => await StartBepAsync(services, "bep_budget_exceeded", maxNodes: 1));
        Assert.Equal("Failed", budgetResult.Status);
        Assert.Equal(BepRuntimeErrorCodes.BudgetExceeded, budgetResult.Error!.Code);
        Assert.Equal("Succeeded", budgetResult.Nodes.Single(node => node.NodeId == "n_a").Status);
        Assert.Equal("Failed", budgetResult.Nodes.Single(node => node.NodeId == "n_b").Status);
        Assert.Equal(BepRuntimeErrorCodes.BudgetExceeded, budgetResult.Nodes.Single(node => node.NodeId == "n_b").ErrorCode);
        Assert.Equal("Skipped", budgetResult.Nodes.Single(node => node.NodeId == "n_end").Status);
    }

    [PostgresFact]
    public async Task Bep_GetInstance_ShouldReturnTrajectoryByInstanceId()
    {
        var definitionJson = """
            {
              "bep_id": "bep_trajectory",
              "version": 1,
              "name": "trajectory",
              "nodes": [
                { "node_id": "n_compute", "type": "compute", "config": { "assignments": [ { "name": "x", "expression": { "kind": "literal", "value": 7 } } ] } },
                { "node_id": "n_end", "type": "end" }
              ],
              "edges": [ { "from": "n_compute", "to": "n_end" } ],
              "output_mapping": { "x": { "kind": "field_ref", "field": "x" } }
            }
            """;

        var instanceId = await WithBepServicesAsync(async services =>
        {
            await RegisterAndPublishBepAsync(services, "bep_trajectory", definitionJson);
            var result = await StartBepAsync(services, "bep_trajectory");
            Assert.Equal("Succeeded", result.Status);
            return result.InstanceId;
        });

        var trajectory = await WithBepServicesAsync(async services =>
        {
            var runtime = services.GetRequiredService<IBepRuntime>();
            var loaded = await runtime.GetInstanceAsync(instanceId, OperatorPrincipal());
            Assert.Null(await runtime.GetInstanceAsync(Guid.NewGuid(), OperatorPrincipal()));
            return loaded;
        });

        Assert.NotNull(trajectory);
        Assert.Equal(instanceId, trajectory!.InstanceId);
        Assert.Equal("Succeeded", trajectory.Status);
        Assert.Equal(7, trajectory.Output!.Value.GetProperty("x").GetInt32());
        Assert.Equal(2, trajectory.Nodes.Count);
        Assert.Contains(trajectory.Nodes, node => node.NodeId == "n_compute" && node.Status == "Succeeded");
        Assert.Contains(trajectory.Nodes, node => node.NodeId == "n_end" && node.Status == "Succeeded");
        Assert.All(trajectory.Nodes, node =>
        {
            Assert.NotNull(node.StartedAt);
            Assert.NotNull(node.CompletedAt);
            Assert.NotNull(node.Input);
            Assert.NotNull(node.Output);
        });
        Assert.True(trajectory.Context.TryGetProperty("n_compute", out _));
        Assert.False(string.IsNullOrWhiteSpace(trajectory.CorrelationId));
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
