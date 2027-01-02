using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Operation.IntegrationTests.Support;
using Xunit;

namespace LowCodePlatform.Operation.IntegrationTests.WriteModel;

public sealed class OperationWriteModelTests : OperationApiTestBase
{
    private const string WriteApplication = "write_app";

    [PostgresFact]
    public async Task NonCrudOperationKinds_FailClosedBeforeTheCrudExecutionPipeline()
    {
        await SavePolicyAsync(SalesDemoApplication, "customer", SalesOperatorRole, RecordScopeAst.All());

        var actionDefinitions = new (string OperationId, string Kind)[]
        {
            ("business_action_blocked", "business_action"),
            ("replace_child_collection_blocked", "replace_child_collection")
        };

        foreach (var (operationId, kind) in actionDefinitions)
        {
            var definition = BuildCreateCustomerDefinition(operationId);
            definition["operation_kind"] = kind;
            definition["schema_version"] = "1.0.0";
            definition["effects"] = new JsonArray();
            definition["domain_events"] = new JsonArray();
            definition["idempotency_policy"]!["required"] = true;

            if (kind == "replace_child_collection")
            {
                var inputSchema = (JsonObject)definition["input_schema"]!;
                var inputProperties = (JsonObject)inputSchema["properties"]!;
                inputProperties["items"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["additionalProperties"] = false,
                        ["required"] = new JsonArray("item_operation"),
                        ["properties"] = new JsonObject
                        {
                            ["item_operation"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("create", "update") },
                            ["item_id"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                            ["item_version"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
                            ["name"] = new JsonObject { ["type"] = "string" }
                        }
                    }
                };
                ((JsonArray)inputSchema["required"]!).Add("items");
                definition["capabilities"] = new JsonArray("aggregate_mutations");
                definition["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
                definition["child_authorization"] = new JsonObject
                {
                    ["create_action"] = "order_item.create",
                    ["update_action"] = "order_item.update",
                    ["delete_action"] = "order_item.delete"
                };
                definition["aggregate_mutations"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["relationship_id"] = "order_items",
                        ["input_field"] = "items",
                        ["operation"] = "replace",
                        ["item_operation_field"] = "item_operation",
                        ["id_field"] = "item_id",
                        ["expected_version_field"] = "item_version"
                    }
                };
            }
            else if (kind == "business_action")
            {
                definition["capabilities"] = new JsonArray("business_action");
                definition["business_action"] = new JsonObject
                {
                    ["action_binding"] = new JsonObject
                    {
                        ["type"] = "operation_sequence",
                        ["steps"] = new JsonArray
                        {
                            new JsonObject { ["operation_id"] = "approve_order", ["version"] = 1 }
                        }
                    },
                    ["failure_policy"] = "fail"
                };
            }
            await RegisterAndPublishForAppAsync(SalesDemoApplication, operationId, definition);
            using var response = await ExecuteForAppAsync(
                SalesDemoApplication,
                operationId,
                BuildCreateExecuteBody(
                    """{ "customer_code": "C-ACTION-BLOCKED", "name": "不得进入 CRUD" }""",
                    operationId + "-key"));

            await AssertErrorAsync(response, 501, "OPERATION_UNSUPPORTED");
        }

        Assert.Equal(1, await Database.CountBusinessRecordsAsync(SalesDemoApplication, "customer"));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task Create_ViaOperation_PersistsRecordWithAuditOutboxAndIdempotentReplay()
    {
        await SavePolicyAsync(SalesDemoApplication, "customer", SalesOperatorRole, RecordScopeAst.All());
        await RegisterAndPublishForAppAsync(SalesDemoApplication, "create_customer", BuildCreateCustomerDefinition("create_customer"));

        var body = BuildCreateExecuteBody(
            """{ "customer_code": "C-OP-001", "name": "操作创建客户", "contact_phone": "13800138000", "address": "测试地址" }""",
            "create-customer-key-1");

        Guid recordId;
        Guid executionId;
        using (var response = await ExecuteForAppAsync(SalesDemoApplication, "create_customer", body))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var json = await ReadJsonAsync(response);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.False(json.GetProperty("idempotency_replayed").GetBoolean());
            Assert.NotEqual(JsonValueKind.Null, json.GetProperty("audit_id").ValueKind);
            Assert.Equal(1, json.GetProperty("events").GetArrayLength());

            var output = json.GetProperty("output");
            recordId = output.GetProperty("record_id").GetGuid();
            executionId = json.GetProperty("execution_id").GetGuid();
            Assert.Equal(1, output.GetProperty("version").GetInt32());
            Assert.Equal("C-OP-001", output.GetProperty("data").GetProperty("customer_code").GetString());
            Assert.Equal("操作创建客户", output.GetProperty("data").GetProperty("name").GetString());
        }

        var record = await Database.GetRecordStateAsync(recordId);
        Assert.NotNull(record);
        Assert.Equal(1, record!.Version);
        Assert.Equal(DepartmentId, record.OwnerDepartmentId);
        Assert.Equal(OperatorId, record.ModifiedBy);
        using (var data = JsonDocument.Parse(record.DataJson))
        {
            Assert.Equal("C-OP-001", data.RootElement.GetProperty("customer_code").GetString());
            Assert.Equal("操作创建客户", data.RootElement.GetProperty("name").GetString());
        }

        Assert.Equal(2, await Database.CountBusinessRecordsAsync(SalesDemoApplication, "customer"));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());

        var audit = Assert.Single(await Database.ListAuditsAsync());
        Assert.Equal(recordId, audit.TargetRecordId);
        Assert.Equal("customer.write", audit.Action);
        Assert.Equal("Succeeded", audit.Result);
        var outbox = Assert.Single(await Database.ListOutboxAsync());
        Assert.Equal("customer.created", outbox.EventType);
        Assert.Equal(recordId, outbox.AggregateId);

        // Same idempotency key + identical input replays without creating a second record.
        using (var replay = await ExecuteForAppAsync(SalesDemoApplication, "create_customer", body))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var json = await ReadJsonAsync(replay);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.True(json.GetProperty("idempotency_replayed").GetBoolean());
            Assert.Equal(executionId, json.GetProperty("execution_id").GetGuid());
            Assert.Equal(recordId, json.GetProperty("output").GetProperty("record_id").GetGuid());
        }

        Assert.Equal(2, await Database.CountBusinessRecordsAsync(SalesDemoApplication, "customer"));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task Create_FieldWritePolicyDenied_Returns403FieldForbiddenWithoutWrites()
    {
        await SavePolicyAsync(
            SalesDemoApplication,
            "customer",
            SalesOperatorRole,
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["name"] = new(FieldPermissionLevel.Hidden)
            });
        await RegisterAndPublishForAppAsync(SalesDemoApplication, "create_customer_denied", BuildCreateCustomerDefinition("create_customer_denied"));

        using var response = await ExecuteForAppAsync(
            SalesDemoApplication,
            "create_customer_denied",
            BuildCreateExecuteBody(
                """{ "customer_code": "C-DENIED-1", "name": "字段策略拒绝" }""",
                "create-denied-key-1"));

        await AssertErrorAsync(response, 403, "OPERATION_FIELD_FORBIDDEN");
        Assert.Equal(1, await Database.CountBusinessRecordsAsync(SalesDemoApplication, "customer"));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task Create_BusinessValidationFailure_Returns422WithoutWrites()
    {
        await SavePolicyAsync(SalesDemoApplication, "customer", SalesOperatorRole, RecordScopeAst.All());
        await RegisterAndPublishForAppAsync(SalesDemoApplication, "create_customer_invalid", BuildCreateCustomerDefinition("create_customer_invalid"));

        using var response = await ExecuteForAppAsync(
            SalesDemoApplication,
            "create_customer_invalid",
            BuildCreateExecuteBody(
                """{ "customer_code": "C-INVALID-1", "name": "" }""",
                "create-invalid-key-1"));

        Assert.Equal(422, (int)response.StatusCode);
        Assert.Equal(1, await Database.CountBusinessRecordsAsync(SalesDemoApplication, "customer"));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task Delete_ViaOperation_SoftDeletesIncrementsVersionAndEnforcesConcurrency()
    {
        await SavePolicyAsync(SalesDemoApplication, "customer", SalesOperatorRole, RecordScopeAst.All());
        await RegisterAndPublishForAppAsync(SalesDemoApplication, "delete_customer", BuildDeleteCustomerDefinition("delete_customer"));

        var deleteBody = BuildDeleteExecuteBody(CustomerId, expectedVersion: 1, idempotencyKey: "delete-customer-key-1");
        using (var response = await ExecuteForAppAsync(SalesDemoApplication, "delete_customer", deleteBody))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var json = await ReadJsonAsync(response);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.Equal(CustomerId, json.GetProperty("output").GetProperty("record_id").GetGuid());
            Assert.True(json.GetProperty("output").GetProperty("deleted").GetBoolean());
        }

        var state = await Database.GetRecordDeleteStateAsync(CustomerId);
        Assert.NotNull(state);
        Assert.Equal(2, state!.Version);
        Assert.NotNull(state.DeletedAt);
        Assert.Equal(OperatorId, state.DeletedBy);
        Assert.Equal(OperatorId, state.ModifiedBy);
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());

        // Replay with the same idempotency key returns the stored result.
        using (var replay = await ExecuteForAppAsync(SalesDemoApplication, "delete_customer", deleteBody))
        {
            Assert.Equal(200, (int)replay.StatusCode);
            var json = await ReadJsonAsync(replay);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            Assert.True(json.GetProperty("idempotency_replayed").GetBoolean());
            Assert.True(json.GetProperty("output").GetProperty("deleted").GetBoolean());
        }

        Assert.Equal(1, await Database.CountExecutionAsync());

        // Repeating the delete without replay is rejected (already deleted).
        using (var repeat = await ExecuteForAppAsync(
                   SalesDemoApplication,
                   "delete_customer",
                   BuildDeleteExecuteBody(CustomerId, expectedVersion: 1, idempotencyKey: "delete-customer-key-2")))
        {
            await AssertErrorAsync(repeat, 409, "OPERATION_CONCURRENCY_CONFLICT");
        }

        // Stale expected_version against an active record is a concurrency conflict.
        var freshCustomerId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-DEL-002", "name": "并发冲突客户" }""");
        using (var conflict = await ExecuteForAppAsync(
                   SalesDemoApplication,
                   "delete_customer",
                   BuildDeleteExecuteBody(freshCustomerId, expectedVersion: 99, idempotencyKey: "delete-customer-key-3")))
        {
            await AssertErrorAsync(conflict, 409, "OPERATION_CONCURRENCY_CONFLICT");
        }

        var freshState = await Database.GetRecordDeleteStateAsync(freshCustomerId);
        Assert.Equal(1, freshState!.Version);
        Assert.Null(freshState.DeletedAt);

        // expected_version is mandatory for delete.
        using (var missingVersion = await ExecuteForAppAsync(
                   SalesDemoApplication,
                   "delete_customer",
                   BuildDeleteExecuteBody(freshCustomerId, expectedVersion: null, idempotencyKey: "delete-customer-key-4")))
        {
            await AssertErrorAsync(missingVersion, 409, "OPERATION_CONCURRENCY_CONFLICT");
        }
    }

    [PostgresFact]
    public async Task Delete_ConcurrentRequestsWithSameExpectedVersion_OnlyOneSucceeds()
    {
        await SavePolicyAsync(SalesDemoApplication, "customer", SalesOperatorRole, RecordScopeAst.All());
        await RegisterAndPublishForAppAsync(SalesDemoApplication, "delete_customer", BuildDeleteCustomerDefinition("delete_customer"));

        var recordId = await CreateRecordAsync(
            "customer",
            """{ "customer_code": "C-DEL-CONCURRENT", "name": "并发删除客户" }""");

        var first = ExecuteForAppAsync(
            SalesDemoApplication,
            "delete_customer",
            BuildDeleteExecuteBody(recordId, expectedVersion: 1, idempotencyKey: "delete-concurrent-key-1"));
        var second = ExecuteForAppAsync(
            SalesDemoApplication,
            "delete_customer",
            BuildDeleteExecuteBody(recordId, expectedVersion: 1, idempotencyKey: "delete-concurrent-key-2"));
        var responses = await Task.WhenAll(first, second);

        var succeeded = responses.Count(static response => (int)response.StatusCode == 200);
        var conflicts = responses.Count(static response => (int)response.StatusCode == 409);
        foreach (var response in responses)
        {
            response.Dispose();
        }

        Assert.Equal(1, succeeded);
        Assert.Equal(1, conflicts);

        var state = await Database.GetRecordDeleteStateAsync(recordId);
        Assert.NotNull(state);
        Assert.Equal(2, state!.Version);
        Assert.NotNull(state.DeletedAt);
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
    }

    [PostgresFact]
    public async Task CreateAggregate_WithChildCollections_InsertsParentAndChildrenAtomically()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());

        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent",
            BuildCreateParentDefinition("create_w_parent", withChildren: true));

        var body = BuildCreateExecuteBody(
            """{ "title": "P-1", "items": [ { "label": "C-1" }, { "label": "C-2" } ] }""",
            "aggregate-create-key-1");
        using var response = await ExecuteForAppAsync(WriteApplication, "create_w_parent", body);

        Assert.Equal(200, (int)response.StatusCode);
        var json = await ReadJsonAsync(response);
        Assert.Equal("Succeeded", json.GetProperty("status").GetString());
        var output = json.GetProperty("output");
        var parentId = output.GetProperty("record_id").GetGuid();
        Assert.Equal(1, output.GetProperty("version").GetInt32());

        var children = output.GetProperty("children").GetProperty("w_parent_children");
        Assert.Equal(2, children.GetArrayLength());
        foreach (var child in children.EnumerateArray())
        {
            Assert.Equal(1, child.GetProperty("version").GetInt32());
            Assert.Equal(parentId, child.GetProperty("data").GetProperty("parent_id").GetGuid());
        }

        Assert.Equal("C-1", children[0].GetProperty("data").GetProperty("label").GetString());
        Assert.Equal("C-2", children[1].GetProperty("data").GetProperty("label").GetString());
        Assert.Equal(1, await Database.CountBusinessRecordsAsync(WriteApplication, "w_parent"));
        Assert.Equal(2, await Database.CountBusinessRecordsAsync(WriteApplication, "w_child"));

        var childRecord = await Database.GetRecordStateAsync(children[0].GetProperty("record_id").GetGuid());
        Assert.NotNull(childRecord);
        using (var data = JsonDocument.Parse(childRecord!.DataJson))
        {
            Assert.Equal(parentId, data.RootElement.GetProperty("parent_id").GetGuid());
            Assert.Equal("C-1", data.RootElement.GetProperty("label").GetString());
        }

        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task CreateAggregate_ChildFailureOrInvalidRelationship_RollsBackWholeTransaction()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent",
            BuildCreateParentDefinition("create_w_parent", withChildren: true));

        // 1) Child business validation failure (missing required label) -> 422 and full rollback.
        using (var validationFailure = await ExecuteForAppAsync(
                   WriteApplication,
                   "create_w_parent",
                   BuildCreateExecuteBody(
                       """{ "title": "P-BAD-VALIDATION", "items": [ { "label": "OK" }, { } ] }""",
                       "aggregate-bad-validation-key")))
        {
            Assert.Equal(422, (int)validationFailure.StatusCode);
        }

        Assert.Equal(0, await Database.CountBusinessRecordsAsync(WriteApplication, "w_parent"));
        Assert.Equal(0, await Database.CountBusinessRecordsAsync(WriteApplication, "w_child"));
        Assert.Equal(0, await Database.CountExecutionAsync());
        Assert.Equal(0, await Database.CountIdempotencyAsync());
        Assert.Equal(0, await Database.CountAuditAsync());
        Assert.Equal(0, await Database.CountOutboxAsync());

        // 2) Child field write policy denial -> 403 and full rollback.
        await SavePolicyAsync(
            WriteApplication,
            "w_child",
            SalesOperatorRole,
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["label"] = new(FieldPermissionLevel.Hidden)
            });
        using (var policyFailure = await ExecuteForAppAsync(
                   WriteApplication,
                   "create_w_parent",
                   BuildCreateExecuteBody(
                       """{ "title": "P-BAD-POLICY", "items": [ { "label": "DENIED" } ] }""",
                       "aggregate-bad-policy-key")))
        {
            await AssertErrorAsync(policyFailure, 403, "OPERATION_FIELD_FORBIDDEN");
        }

        Assert.Equal(0, await Database.CountBusinessRecordsAsync(WriteApplication, "w_parent"));
        Assert.Equal(0, await Database.CountBusinessRecordsAsync(WriteApplication, "w_child"));
        Assert.Equal(0, await Database.CountExecutionAsync());

        // 3) Unknown / invalid relationship in definition -> 422 and no partial writes.
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_bad_rel",
            BuildCreateParentDefinition("create_w_parent_bad_rel", withChildren: true, relationshipId: "missing_relationship"));
        using (var relationshipFailure = await ExecuteForAppAsync(
                   WriteApplication,
                   "create_w_parent_bad_rel",
                   BuildCreateExecuteBody(
                       """{ "title": "P-BAD-REL", "items": [ { "label": "OK" } ] }""",
                       "aggregate-bad-rel-key")))
        {
            Assert.Equal(422, (int)relationshipFailure.StatusCode);
        }

        Assert.Equal(0, await Database.CountBusinessRecordsAsync(WriteApplication, "w_parent"));
        Assert.Equal(0, await Database.CountBusinessRecordsAsync(WriteApplication, "w_child"));
        Assert.Equal(0, await Database.CountExecutionAsync());
    }

    [PostgresFact]
    public async Task ChildUpdate_UpdatesAuthorizedChildrenAtomicallyThroughBusinessDataPort()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_update",
            BuildCreateParentDefinition("create_w_parent_for_child_update", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_update",
            BuildCreateExecuteBody(
                """{ "title": "P-CHILD-UPDATE", "items": [ { "label": "before-1" }, { "label": "before-2" } ] }""",
                "child-update-parent-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var children = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children");
        var firstChildId = children[0].GetProperty("record_id").GetGuid();
        var secondChildId = children[1].GetProperty("record_id").GetGuid();

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "update_w_parent_children",
            BuildChildUpdateDefinition("update_w_parent_children"));

        var input = new JsonObject
        {
            ["order_id"] = parentId.ToString("D"),
            ["lines"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = firstChildId.ToString("D"),
                    ["version"] = 1,
                    ["label"] = "after-1"
                },
                new JsonObject
                {
                    ["id"] = secondChildId.ToString("D"),
                    ["version"] = 1,
                    ["label"] = "after-2"
                }
            }
        };
        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-update-success",
            ["input"] = input
        };

        using var response = await ExecuteForAppAsync(
            WriteApplication,
            "update_w_parent_children",
            request.ToJsonString());
        Assert.Equal(200, (int)response.StatusCode);
        var json = await ReadJsonAsync(response);
        Assert.Equal("Succeeded", json.GetProperty("status").GetString());
        var outputChildren = json.GetProperty("output").GetProperty("children").GetProperty("w_parent_children");
        Assert.Equal(2, outputChildren.GetArrayLength());
        Assert.Equal("after-1", outputChildren[0].GetProperty("data").GetProperty("label").GetString());
        Assert.Equal("after-2", outputChildren[1].GetProperty("data").GetProperty("label").GetString());
        Assert.Equal(2, outputChildren[0].GetProperty("version").GetInt64());
        Assert.Equal(2, outputChildren[1].GetProperty("version").GetInt64());

        var firstState = await Database.GetRecordStateAsync(firstChildId);
        var secondState = await Database.GetRecordStateAsync(secondChildId);
        Assert.NotNull(firstState);
        Assert.NotNull(secondState);
        using (var firstData = JsonDocument.Parse(firstState!.DataJson))
        {
            Assert.Equal("after-1", firstData.RootElement.GetProperty("label").GetString());
            Assert.Equal(parentId, firstData.RootElement.GetProperty("parent_id").GetGuid());
        }
        using (var secondData = JsonDocument.Parse(secondState!.DataJson))
        {
            Assert.Equal("after-2", secondData.RootElement.GetProperty("label").GetString());
            Assert.Equal(parentId, secondData.RootElement.GetProperty("parent_id").GetGuid());
        }

        var parentState = await Database.GetRecordStateAsync(parentId);
        Assert.NotNull(parentState);
        Assert.Equal(1, parentState!.Version);
        Assert.Equal(2, await Database.CountExecutionAsync());
        Assert.Equal(2, await Database.CountIdempotencyAsync());
        Assert.Equal(2, await Database.CountAuditAsync());
        Assert.Equal(3, await Database.CountOutboxAsync());

        // A replay must re-evaluate parent/child A3 policy and project child output/events
        // using the current child field policy; it must not execute the updates again.
        using var replay = await ExecuteForAppAsync(
            WriteApplication,
            "update_w_parent_children",
            request.ToJsonString());
        Assert.Equal(200, (int)replay.StatusCode);
        var replayJson = await ReadJsonAsync(replay);
        Assert.True(replayJson.GetProperty("idempotency_replayed").GetBoolean());
        Assert.Equal(
            "after-1",
            replayJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children")[0]
                .GetProperty("data").GetProperty("label").GetString());
        var replayEvents = replayJson.GetProperty("events");
        Assert.Equal(2, replayEvents.GetArrayLength());
        var replayEventRecordIds = replayEvents.EnumerateArray()
            .Select(static item => item.GetProperty("payload").GetProperty("record_id").GetGuid())
            .ToHashSet();
        Assert.Contains(firstChildId, replayEventRecordIds);
        Assert.Contains(secondChildId, replayEventRecordIds);
        Assert.Equal(2, await Database.CountExecutionAsync());
        Assert.Equal(2, await Database.CountIdempotencyAsync());
        Assert.Equal(2, await Database.CountAuditAsync());
        Assert.Equal(3, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ReplaceChildCollection_CreatesUpdatesAndDeletesOmittedChildrenAtomically()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace",
            BuildCreateParentDefinition("create_w_parent_for_replace", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace",
            BuildCreateExecuteBody(
                """{ "title": "P-REPLACE", "items": [ { "label": "before-keep" }, { "label": "before-remove" } ] }""",
                "replace-parent-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var existing = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children");
        var keepId = existing[0].GetProperty("record_id").GetGuid();
        var removeId = existing[1].GetProperty("record_id").GetGuid();

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "replace_w_parent_children",
            BuildReplaceChildCollectionDefinition("replace_w_parent_children"));

        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "replace-child-collection-success",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["item_operation"] = "update",
                        ["id"] = keepId.ToString("D"),
                        ["version"] = 1,
                        ["label"] = "after-keep"
                    },
                    new JsonObject
                    {
                        ["item_operation"] = "create",
                        ["label"] = "new-child"
                    }
                }
            }
        };

        using var response = await ExecuteForAppAsync(
            WriteApplication,
            "replace_w_parent_children",
            request.ToJsonString());
        Assert.Equal(200, (int)response.StatusCode);
        var json = await ReadJsonAsync(response);
        Assert.Equal("Succeeded", json.GetProperty("status").GetString());
        var output = json.GetProperty("output").GetProperty("children").GetProperty("w_parent_children");
        Assert.Equal(2, output.GetArrayLength());
        Assert.Equal(keepId, output[0].GetProperty("record_id").GetGuid());
        Assert.Equal("after-keep", output[0].GetProperty("data").GetProperty("label").GetString());
        Assert.Equal("new-child", output[1].GetProperty("data").GetProperty("label").GetString());

        var keptState = await Database.GetRecordStateAsync(keepId);
        var removedState = await Database.GetRecordDeleteStateAsync(removeId);
        var createdChildId = output[1].GetProperty("record_id").GetGuid();
        var newState = await Database.GetRecordStateAsync(createdChildId);
        Assert.NotNull(keptState);
        Assert.Equal(2, keptState!.Version);
        Assert.NotNull(removedState);
        Assert.NotNull(removedState!.DeletedAt);
        Assert.NotNull(newState);
        Assert.Equal(1, newState!.Version);
        var parentState = await Database.GetRecordStateAsync(parentId);
        Assert.NotNull(parentState);
        Assert.Equal(2, parentState!.Version);

        var staleParentRequest = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "replace-child-collection-stale-parent",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray()
            }
        };
        using (var staleParent = await ExecuteForAppAsync(
                   WriteApplication,
                   "replace_w_parent_children",
                   staleParentRequest.ToJsonString()))
        {
            await AssertErrorAsync(staleParent, 409, "OPERATION_CONCURRENCY_CONFLICT");
        }

        Assert.Equal(2, await Database.CountExecutionAsync());
        Assert.Equal(2, await Database.CountIdempotencyAsync());
        Assert.Equal(2, await Database.CountAuditAsync());
        Assert.Equal(4, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ReplaceChildCollection_MissingRelationshipFieldLeavesCollectionUnchanged()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace_missing",
            BuildCreateParentDefinition("create_w_parent_for_replace_missing", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace_missing",
            BuildCreateExecuteBody(
                """{ "title": "P-REPLACE-MISSING", "items": [ { "label": "leave-alone" } ] }""",
                "replace-missing-parent-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var childId = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children")[0]
            .GetProperty("record_id").GetGuid();

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "replace_w_parent_children_missing",
            BuildReplaceChildCollectionDefinition("replace_w_parent_children_missing"));
        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "replace-child-collection-missing",
            ["input"] = new JsonObject { ["order_id"] = parentId.ToString("D") }
        };
        using var response = await ExecuteForAppAsync(WriteApplication, "replace_w_parent_children_missing", request.ToJsonString());
        Assert.Equal(200, (int)response.StatusCode);
        var json = await ReadJsonAsync(response);
        Assert.False(json.GetProperty("output").GetProperty("children").TryGetProperty("w_parent_children", out _));

        var childState = await Database.GetRecordStateAsync(childId);
        var parentState = await Database.GetRecordStateAsync(parentId);
        Assert.NotNull(childState);
        Assert.NotNull(parentState);
        Assert.Equal(1, childState!.Version);
        Assert.Equal(1, parentState!.Version);
        using var childData = JsonDocument.Parse(childState.DataJson);
        Assert.Equal("leave-alone", childData.RootElement.GetProperty("label").GetString());
        Assert.Equal(parentId, childData.RootElement.GetProperty("parent_id").GetGuid());
        Assert.Equal(2, await Database.CountExecutionAsync());
        Assert.Equal(2, await Database.CountIdempotencyAsync());
        Assert.Equal(2, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ReplaceChildCollection_EmptyDesiredCollectionClearsExistingChildren()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace_empty",
            BuildCreateParentDefinition("create_w_parent_for_replace_empty", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace_empty",
            BuildCreateExecuteBody(
                """{ "title": "P-REPLACE-EMPTY", "items": [ { "label": "remove-1" }, { "label": "remove-2" } ] }""",
                "replace-empty-parent-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var children = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children");
        var childIds = new[] { children[0].GetProperty("record_id").GetGuid(), children[1].GetProperty("record_id").GetGuid() };

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "replace_w_parent_children_empty",
            BuildReplaceChildCollectionDefinition("replace_w_parent_children_empty"));

        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "replace-child-collection-empty",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray()
            }
        };
        using var response = await ExecuteForAppAsync(
            WriteApplication,
            "replace_w_parent_children_empty",
            request.ToJsonString());
        Assert.Equal(200, (int)response.StatusCode);
        var json = await ReadJsonAsync(response);
        Assert.Equal(0, json.GetProperty("output").GetProperty("children").GetProperty("w_parent_children").GetArrayLength());

        foreach (var childId in childIds)
        {
            var state = await Database.GetRecordDeleteStateAsync(childId);
            Assert.NotNull(state);
            Assert.NotNull(state!.DeletedAt);
        }
        var parentState = await Database.GetRecordStateAsync(parentId);
        Assert.NotNull(parentState);
        Assert.Equal(2, parentState!.Version);
        Assert.Equal(2, await Database.CountExecutionAsync());
        Assert.Equal(2, await Database.CountIdempotencyAsync());
        Assert.Equal(2, await Database.CountAuditAsync());
        Assert.Equal(3, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ReplaceChildCollection_RestrictPolicyRejectsOmittedChildren()
    {
        await SeedWriteApplicationAsync(deletePolicy: "restrict");
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace_restrict",
            BuildCreateParentDefinition("create_w_parent_for_replace_restrict", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace_restrict",
            BuildCreateExecuteBody(
                """{ "title": "P-REPLACE-RESTRICT", "items": [ { "label": "must-stay" } ] }""",
                "replace-restrict-parent-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var childId = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children")[0]
            .GetProperty("record_id").GetGuid();

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "replace_w_parent_children_restrict",
            BuildReplaceChildCollectionDefinition("replace_w_parent_children_restrict"));
        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "replace-restrict-denied",
            ["input"] = new JsonObject { ["order_id"] = parentId.ToString("D"), ["lines"] = new JsonArray() }
        };
        using var response = await ExecuteForAppAsync(WriteApplication, "replace_w_parent_children_restrict", request.ToJsonString());
        await AssertErrorAsync(response, 409, "OPERATION_DELETE_RESTRICTED");

        var state = await Database.GetRecordDeleteStateAsync(childId);
        Assert.NotNull(state);
        Assert.Null(state!.DeletedAt);
        Assert.Equal(1, state.Version);
        var parentState = await Database.GetRecordStateAsync(parentId);
        Assert.NotNull(parentState);
        Assert.Equal(1, parentState!.Version);
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ReplaceChildCollection_SetNullPolicyDetachesOmittedChildren()
    {
        await SeedWriteApplicationAsync(deletePolicy: "set_null", parentReferenceRequired: false);
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace_set_null",
            BuildCreateParentDefinition("create_w_parent_for_replace_set_null", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace_set_null",
            BuildCreateExecuteBody(
                """{ "title": "P-REPLACE-SET-NULL", "items": [ { "label": "detach-me" } ] }""",
                "replace-set-null-parent-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var childId = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children")[0]
            .GetProperty("record_id").GetGuid();

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "replace_w_parent_children_set_null",
            BuildReplaceChildCollectionDefinition("replace_w_parent_children_set_null"));
        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "replace-set-null-detach",
            ["input"] = new JsonObject { ["order_id"] = parentId.ToString("D"), ["lines"] = new JsonArray() }
        };
        using var response = await ExecuteForAppAsync(WriteApplication, "replace_w_parent_children_set_null", request.ToJsonString());
        Assert.Equal(200, (int)response.StatusCode);

        var state = await Database.GetRecordStateAsync(childId);
        Assert.NotNull(state);
        Assert.Equal(2, state!.Version);
        var parentState = await Database.GetRecordStateAsync(parentId);
        Assert.NotNull(parentState);
        Assert.Equal(2, parentState!.Version);
        using var data = JsonDocument.Parse(state.DataJson);
        Assert.Equal(JsonValueKind.Null, data.RootElement.GetProperty("parent_id").ValueKind);
        Assert.Equal(2, await Database.CountExecutionAsync());
        Assert.Equal(2, await Database.CountIdempotencyAsync());
        Assert.Equal(2, await Database.CountAuditAsync());
        Assert.Equal(2, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ReplaceChildCollection_StaleChildVersionRollsBackTheWholeReplacement()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace_rollback",
            BuildCreateParentDefinition("create_w_parent_for_replace_rollback", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_replace_rollback",
            BuildCreateExecuteBody(
                """{ "title": "P-REPLACE-ROLLBACK", "items": [ { "label": "before-1" }, { "label": "before-2" } ] }""",
                "replace-rollback-parent-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var children = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children");
        var firstChildId = children[0].GetProperty("record_id").GetGuid();
        var secondChildId = children[1].GetProperty("record_id").GetGuid();

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "replace_w_parent_children_rollback",
            BuildReplaceChildCollectionDefinition("replace_w_parent_children_rollback"));

        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "replace-child-collection-stale",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["item_operation"] = "update",
                        ["id"] = firstChildId.ToString("D"),
                        ["version"] = 1,
                        ["label"] = "must-rollback"
                    },
                    new JsonObject
                    {
                        ["item_operation"] = "update",
                        ["id"] = secondChildId.ToString("D"),
                        ["version"] = 99,
                        ["label"] = "stale"
                    }
                }
            }
        };

        using var response = await ExecuteForAppAsync(
            WriteApplication,
            "replace_w_parent_children_rollback",
            request.ToJsonString());
        await AssertErrorAsync(response, 409, "OPERATION_CHILD_VERSION_CONFLICT");

        var firstState = await Database.GetRecordStateAsync(firstChildId);
        var secondState = await Database.GetRecordStateAsync(secondChildId);
        Assert.NotNull(firstState);
        Assert.NotNull(secondState);
        Assert.Equal(1, firstState!.Version);
        Assert.Equal(1, secondState!.Version);
        var parentState = await Database.GetRecordStateAsync(parentId);
        Assert.NotNull(parentState);
        Assert.Equal(1, parentState!.Version);
        using var firstData = JsonDocument.Parse(firstState.DataJson);
        Assert.Equal("before-1", firstData.RootElement.GetProperty("label").GetString());
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ChildUpdate_StaleSecondChildVersionRollsBackTheWholeAggregate()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_update_rollback",
            BuildCreateParentDefinition("create_w_parent_for_child_update_rollback", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_update_rollback",
            BuildCreateExecuteBody(
                """{ "title": "P-CHILD-ROLLBACK", "items": [ { "label": "before-1" }, { "label": "before-2" } ] }""",
                "child-update-rollback-parent"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var children = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children");
        var firstChildId = children[0].GetProperty("record_id").GetGuid();
        var secondChildId = children[1].GetProperty("record_id").GetGuid();

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "update_w_parent_children_rollback",
            BuildChildUpdateDefinition("update_w_parent_children_rollback"));

        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-update-stale-child",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject { ["id"] = firstChildId.ToString("D"), ["version"] = 1, ["label"] = "must-rollback" },
                    new JsonObject { ["id"] = secondChildId.ToString("D"), ["version"] = 99, ["label"] = "stale" }
                }
            }
        };

        using var response = await ExecuteForAppAsync(
            WriteApplication,
            "update_w_parent_children_rollback",
            request.ToJsonString());
        await AssertErrorAsync(response, 409, "OPERATION_CHILD_VERSION_CONFLICT");

        var firstState = await Database.GetRecordStateAsync(firstChildId);
        var secondState = await Database.GetRecordStateAsync(secondChildId);
        Assert.NotNull(firstState);
        Assert.NotNull(secondState);
        Assert.Equal(1, firstState!.Version);
        Assert.Equal(1, secondState!.Version);
        using (var firstData = JsonDocument.Parse(firstState.DataJson))
        {
            Assert.Equal("before-1", firstData.RootElement.GetProperty("label").GetString());
        }
        using (var secondData = JsonDocument.Parse(secondState.DataJson))
        {
            Assert.Equal("before-2", secondData.RootElement.GetProperty("label").GetString());
        }

        // Only the parent-create operation is persisted; failed aggregate execution rolls back
        // its execution, idempotency, audit, outbox and the first child's update.
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());

        // A3 field policy is evaluated against the actual child patch, not only the parent.
        await SavePolicyAsync(
            WriteApplication,
            "w_child",
            SalesOperatorRole,
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["label"] = new(LowCodePlatform.Authorization.Contracts.FieldPermissionLevel.Hidden)
            });
        var deniedRequest = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-update-field-denied",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject { ["id"] = firstChildId.ToString("D"), ["version"] = 1, ["label"] = "denied" }
                }
            }
        };
        using (var fieldDenied = await ExecuteForAppAsync(
                   WriteApplication,
                   "update_w_parent_children_rollback",
                   deniedRequest.ToJsonString()))
        {
            await AssertErrorAsync(fieldDenied, 403, "OPERATION_CHILD_FIELD_FORBIDDEN");
        }

        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ChildDelete_DeletesAuthorizedChildrenAndReplaysSafely()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_delete",
            BuildCreateParentDefinition("create_w_parent_for_child_delete", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_delete",
            BuildCreateExecuteBody(
                """{ "title": "P-CHILD-DELETE", "items": [ { "label": "delete-1" }, { "label": "delete-2" } ] }""",
                "child-delete-parent-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var children = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children");
        var firstChildId = children[0].GetProperty("record_id").GetGuid();
        var secondChildId = children[1].GetProperty("record_id").GetGuid();

        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "delete_w_parent_children",
            BuildChildDeleteDefinition("delete_w_parent_children"));

        var duplicateChildRequest = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-delete-duplicate-child",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject { ["id"] = firstChildId.ToString("D"), ["version"] = 1 },
                    new JsonObject { ["id"] = firstChildId.ToString("D"), ["version"] = 1 }
                }
            }
        };
        using (var duplicateChild = await ExecuteForAppAsync(
                   WriteApplication,
                   "delete_w_parent_children",
                   duplicateChildRequest.ToJsonString()))
        {
            await AssertErrorAsync(duplicateChild, 422, "OPERATION_CHILD_COLLECTION_INVALID");
        }

        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());

        var staleRequest = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-delete-stale-second",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject { ["id"] = firstChildId.ToString("D"), ["version"] = 1 },
                    new JsonObject { ["id"] = secondChildId.ToString("D"), ["version"] = 99 }
                }
            }
        };
        using (var stale = await ExecuteForAppAsync(
                   WriteApplication,
                   "delete_w_parent_children",
                   staleRequest.ToJsonString()))
        {
            await AssertErrorAsync(stale, 409, "OPERATION_CHILD_VERSION_CONFLICT");
        }

        var firstBeforeDelete = await Database.GetRecordDeleteStateAsync(firstChildId);
        var secondBeforeDelete = await Database.GetRecordDeleteStateAsync(secondChildId);
        Assert.NotNull(firstBeforeDelete);
        Assert.NotNull(secondBeforeDelete);
        Assert.Null(firstBeforeDelete!.DeletedAt);
        Assert.Null(secondBeforeDelete!.DeletedAt);
        Assert.Equal(1, firstBeforeDelete.Version);
        Assert.Equal(1, secondBeforeDelete.Version);
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());

        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-delete-success",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject { ["id"] = firstChildId.ToString("D"), ["version"] = 1 },
                    new JsonObject { ["id"] = secondChildId.ToString("D"), ["version"] = 1 }
                }
            }
        };

        using (var response = await ExecuteForAppAsync(
                   WriteApplication,
                   "delete_w_parent_children",
                   request.ToJsonString()))
        {
            Assert.Equal(200, (int)response.StatusCode);
            var json = await ReadJsonAsync(response);
            var deleted = json.GetProperty("output").GetProperty("children").GetProperty("w_parent_children");
            Assert.Equal(2, deleted.GetArrayLength());
            Assert.True(deleted[0].GetProperty("deleted").GetBoolean());
            Assert.True(deleted[1].GetProperty("deleted").GetBoolean());
            Assert.Equal(2, json.GetProperty("events").GetArrayLength());
        }

        var firstState = await Database.GetRecordDeleteStateAsync(firstChildId);
        var secondState = await Database.GetRecordDeleteStateAsync(secondChildId);
        Assert.NotNull(firstState);
        Assert.NotNull(secondState);
        Assert.Equal(2, firstState!.Version);
        Assert.Equal(2, secondState!.Version);
        Assert.NotNull(firstState.DeletedAt);
        Assert.NotNull(secondState.DeletedAt);

        using var replay = await ExecuteForAppAsync(
            WriteApplication,
            "delete_w_parent_children",
            request.ToJsonString());
        Assert.Equal(200, (int)replay.StatusCode);
        var replayJson = await ReadJsonAsync(replay);
        Assert.True(replayJson.GetProperty("idempotency_replayed").GetBoolean());
        Assert.Equal(
            2,
            replayJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children").GetArrayLength());
        Assert.Equal(2, await Database.CountExecutionAsync());
        Assert.Equal(2, await Database.CountIdempotencyAsync());
        Assert.Equal(2, await Database.CountAuditAsync());
        Assert.Equal(3, await Database.CountOutboxAsync());

        // A replay must re-evaluate current A3 record scope, even though the child is already
        // soft-deleted and the original execution succeeded.
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.None());
        using var deniedReplay = await ExecuteForAppAsync(
            WriteApplication,
            "delete_w_parent_children",
            request.ToJsonString());
        await AssertErrorAsync(deniedReplay, 403, "OPERATION_CHILD_FORBIDDEN");
        Assert.Equal(2, await Database.CountExecutionAsync());
        Assert.Equal(2, await Database.CountIdempotencyAsync());
        Assert.Equal(2, await Database.CountAuditAsync());
        Assert.Equal(3, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ChildDelete_ExplicitRestrictAndCascadeOverridesRemainFailClosed()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_delete_policy",
            BuildCreateParentDefinition("create_w_parent_for_delete_policy", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_delete_policy",
            BuildCreateExecuteBody(
                """{ "title": "P-DELETE-POLICY", "items": [ { "label": "keep-me" } ] }""",
                "child-delete-policy-parent-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var childId = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children")[0]
            .GetProperty("record_id").GetGuid();

        foreach (var deleteMode in new[] { "restrict", "cascade" })
        {
            var operationId = "delete_w_parent_children_" + deleteMode;
            var definition = BuildChildDeleteDefinition(operationId);
            ((JsonObject)((JsonArray)definition["aggregate_mutations"]!)[0]!)["delete_mode"] = deleteMode;
            await RegisterAndPublishForAppAsync(WriteApplication, operationId, definition);

            var request = new JsonObject
            {
                ["target_record_id"] = parentId.ToString("D"),
                ["expected_version"] = 1,
                ["idempotency_key"] = "child-delete-policy-" + deleteMode,
                ["input"] = new JsonObject
                {
                    ["order_id"] = parentId.ToString("D"),
                    ["lines"] = new JsonArray
                    {
                        new JsonObject { ["id"] = childId.ToString("D"), ["version"] = 1 }
                    }
                }
            };

            using var response = await ExecuteForAppAsync(
                WriteApplication,
                operationId,
                request.ToJsonString());
            await AssertErrorAsync(response, 501, "OPERATION_UNSUPPORTED");

            var child = await Database.GetRecordDeleteStateAsync(childId);
            Assert.NotNull(child);
            Assert.Null(child!.DeletedAt);
            Assert.Equal(1, child.Version);
        }

        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
    }

    [PostgresFact]
    public async Task ChildUpdate_CannotMutateAChildOwnedByAnotherParent()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_ownership",
            BuildCreateParentDefinition("create_w_parent_for_child_ownership", withChildren: true));

        async Task<(Guid ParentId, Guid ChildId)> CreateParentWithChildAsync(string title, string key)
        {
            using var response = await ExecuteForAppAsync(
                WriteApplication,
                "create_w_parent_for_child_ownership",
                BuildCreateExecuteBody(
                    JsonSerializer.Serialize(new { title, items = new[] { new { label = title + "-child" } } }),
                    key));
            Assert.Equal(200, (int)response.StatusCode);
            var json = await ReadJsonAsync(response);
            var output = json.GetProperty("output");
            return (
                output.GetProperty("record_id").GetGuid(),
                output.GetProperty("children").GetProperty("w_parent_children")[0].GetProperty("record_id").GetGuid());
        }

        var first = await CreateParentWithChildAsync("P-OWNER-1", "child-owner-parent-1");
        var second = await CreateParentWithChildAsync("P-OWNER-2", "child-owner-parent-2");
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "update_w_parent_children_ownership",
            BuildChildUpdateDefinition("update_w_parent_children_ownership"));

        var request = new JsonObject
        {
            ["target_record_id"] = second.ParentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-update-cross-parent",
            ["input"] = new JsonObject
            {
                ["order_id"] = second.ParentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = first.ChildId.ToString("D"),
                        ["version"] = 1,
                        ["label"] = "forged-parent"
                    }
                }
            }
        };

        using var response = await ExecuteForAppAsync(
            WriteApplication,
            "update_w_parent_children_ownership",
            request.ToJsonString());
        await AssertErrorAsync(response, 404, "OPERATION_CHILD_NOT_FOUND");

        var childState = await Database.GetRecordStateAsync(first.ChildId);
        Assert.NotNull(childState);
        Assert.Equal(1, childState!.Version);
        using var childData = JsonDocument.Parse(childState.DataJson);
        Assert.Equal("P-OWNER-1-child", childData.RootElement.GetProperty("label").GetString());
        Assert.Equal(first.ParentId, childData.RootElement.GetProperty("parent_id").GetGuid());
        Assert.Equal(2, await Database.CountExecutionAsync());
        Assert.Equal(2, await Database.CountIdempotencyAsync());
        Assert.Equal(2, await Database.CountAuditAsync());
        Assert.Equal(2, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ChildUpdate_EnforcesParentRecordScopeBeforeBusinessDataWrite()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_update_parent_scope",
            BuildCreateParentDefinition("create_w_parent_for_child_update_parent_scope", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_update_parent_scope",
            BuildCreateExecuteBody(
                """{ "title": "P-CHILD-UPDATE-PARENT-SCOPE", "items": [ { "label": "before-parent-scope" } ] }""",
                "child-update-parent-scope-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var childId = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children")[0]
            .GetProperty("record_id").GetGuid();

        var otherDepartmentId = await Database.CreateDepartmentAsync("dept_child_update_parent_other", "父记录更新测试部门");
        await Database.SetRecordOwnerDepartmentAsync(parentId, otherDepartmentId);
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.CurrentDepartment());
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "update_w_parent_children_parent_scope",
            BuildChildUpdateDefinition("update_w_parent_children_parent_scope"));

        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-update-parent-record-scope",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = childId.ToString("D"),
                        ["version"] = 1,
                        ["label"] = "must-not-update"
                    }
                }
            }
        };

        using var response = await ExecuteForAppAsync(
            WriteApplication,
            "update_w_parent_children_parent_scope",
            request.ToJsonString());
        await AssertErrorAsync(response, 403, "OPERATION_FORBIDDEN");

        var childState = await Database.GetRecordStateAsync(childId);
        Assert.NotNull(childState);
        Assert.Equal(1, childState!.Version);
        using var childData = JsonDocument.Parse(childState.DataJson);
        Assert.Equal("before-parent-scope", childData.RootElement.GetProperty("label").GetString());
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ChildUpdate_EnforcesChildRecordScopeBeforeBusinessDataWrite()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.CurrentDepartment());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_update_scope",
            BuildCreateParentDefinition("create_w_parent_for_child_update_scope", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_update_scope",
            BuildCreateExecuteBody(
                """{ "title": "P-CHILD-UPDATE-SCOPE", "items": [ { "label": "before-scope" } ] }""",
                "child-update-scope-parent-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var childId = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children")[0]
            .GetProperty("record_id").GetGuid();

        var otherDepartmentId = await Database.CreateDepartmentAsync("dept_child_update_other", "子记录更新测试部门");
        await Database.SetRecordOwnerDepartmentAsync(childId, otherDepartmentId);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "update_w_parent_children_scope",
            BuildChildUpdateDefinition("update_w_parent_children_scope"));

        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-update-record-scope",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = childId.ToString("D"),
                        ["version"] = 1,
                        ["label"] = "must-not-update"
                    }
                }
            }
        };

        using var response = await ExecuteForAppAsync(
            WriteApplication,
            "update_w_parent_children_scope",
            request.ToJsonString());
        await AssertErrorAsync(response, 403, "OPERATION_CHILD_FORBIDDEN");

        var childState = await Database.GetRecordStateAsync(childId);
        Assert.NotNull(childState);
        Assert.Equal(1, childState!.Version);
        using var childData = JsonDocument.Parse(childState.DataJson);
        Assert.Equal("before-scope", childData.RootElement.GetProperty("label").GetString());
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ChildDelete_EnforcesParentRecordScopeBeforeSoftDelete()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_delete_parent_scope",
            BuildCreateParentDefinition("create_w_parent_for_child_delete_parent_scope", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_delete_parent_scope",
            BuildCreateExecuteBody(
                """{ "title": "P-CHILD-DELETE-PARENT-SCOPE", "items": [ { "label": "parent-scope-protected" } ] }""",
                "child-delete-parent-scope-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var childId = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children")[0]
            .GetProperty("record_id").GetGuid();

        var otherDepartmentId = await Database.CreateDepartmentAsync("dept_child_delete_parent_other", "父记录删除测试部门");
        await Database.SetRecordOwnerDepartmentAsync(parentId, otherDepartmentId);
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.CurrentDepartment());
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "delete_w_parent_children_parent_scope",
            BuildChildDeleteDefinition("delete_w_parent_children_parent_scope"));

        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-delete-parent-record-scope",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject { ["id"] = childId.ToString("D"), ["version"] = 1 }
                }
            }
        };

        using var response = await ExecuteForAppAsync(
            WriteApplication,
            "delete_w_parent_children_parent_scope",
            request.ToJsonString());
        await AssertErrorAsync(response, 403, "OPERATION_FORBIDDEN");

        var childState = await Database.GetRecordDeleteStateAsync(childId);
        Assert.NotNull(childState);
        Assert.Null(childState!.DeletedAt);
        Assert.Equal(1, childState.Version);
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ChildDelete_EnforcesChildRecordScopeBeforeSoftDelete()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.CurrentDepartment());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_delete_scope",
            BuildCreateParentDefinition("create_w_parent_for_child_delete_scope", withChildren: true));

        using var created = await ExecuteForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_delete_scope",
            BuildCreateExecuteBody(
                """{ "title": "P-CHILD-DELETE-SCOPE", "items": [ { "label": "scope-protected" } ] }""",
                "child-delete-scope-parent-create"));
        Assert.Equal(200, (int)created.StatusCode);
        var createdJson = await ReadJsonAsync(created);
        var parentId = createdJson.GetProperty("output").GetProperty("record_id").GetGuid();
        var childId = createdJson.GetProperty("output").GetProperty("children").GetProperty("w_parent_children")[0]
            .GetProperty("record_id").GetGuid();

        var otherDepartmentId = await Database.CreateDepartmentAsync("dept_child_delete_other", "子记录删除测试部门");
        await Database.SetRecordOwnerDepartmentAsync(childId, otherDepartmentId);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "delete_w_parent_children_scope",
            BuildChildDeleteDefinition("delete_w_parent_children_scope"));

        var request = new JsonObject
        {
            ["target_record_id"] = parentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-delete-record-scope",
            ["input"] = new JsonObject
            {
                ["order_id"] = parentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject { ["id"] = childId.ToString("D"), ["version"] = 1 }
                }
            }
        };

        using var response = await ExecuteForAppAsync(
            WriteApplication,
            "delete_w_parent_children_scope",
            request.ToJsonString());
        await AssertErrorAsync(response, 403, "OPERATION_CHILD_FORBIDDEN");

        var childState = await Database.GetRecordDeleteStateAsync(childId);
        Assert.NotNull(childState);
        Assert.Null(childState!.DeletedAt);
        Assert.Equal(1, childState.Version);
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ChildDelete_CannotDeleteAChildOwnedByAnotherParent()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_parent_for_child_delete_ownership",
            BuildCreateParentDefinition("create_w_parent_for_child_delete_ownership", withChildren: true));

        async Task<(Guid ParentId, Guid ChildId)> CreateParentWithChildAsync(string title, string key)
        {
            using var response = await ExecuteForAppAsync(
                WriteApplication,
                "create_w_parent_for_child_delete_ownership",
                BuildCreateExecuteBody(
                    JsonSerializer.Serialize(new { title, items = new[] { new { label = title + "-child" } } }),
                    key));
            Assert.Equal(200, (int)response.StatusCode);
            var json = await ReadJsonAsync(response);
            var output = json.GetProperty("output");
            return (
                output.GetProperty("record_id").GetGuid(),
                output.GetProperty("children").GetProperty("w_parent_children")[0].GetProperty("record_id").GetGuid());
        }

        var first = await CreateParentWithChildAsync("P-DELETE-OWNER-1", "child-delete-owner-parent-1");
        var second = await CreateParentWithChildAsync("P-DELETE-OWNER-2", "child-delete-owner-parent-2");
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "delete_w_parent_children_ownership",
            BuildChildDeleteDefinition("delete_w_parent_children_ownership"));

        var request = new JsonObject
        {
            ["target_record_id"] = second.ParentId.ToString("D"),
            ["expected_version"] = 1,
            ["idempotency_key"] = "child-delete-cross-parent",
            ["input"] = new JsonObject
            {
                ["order_id"] = second.ParentId.ToString("D"),
                ["lines"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = first.ChildId.ToString("D"),
                        ["version"] = 1
                    }
                }
            }
        };

        using var response = await ExecuteForAppAsync(
            WriteApplication,
            "delete_w_parent_children_ownership",
            request.ToJsonString());
        await AssertErrorAsync(response, 404, "OPERATION_CHILD_NOT_FOUND");

        var childState = await Database.GetRecordDeleteStateAsync(first.ChildId);
        Assert.NotNull(childState);
        Assert.Null(childState!.DeletedAt);
        Assert.Equal(1, childState.Version);
        Assert.Equal(2, await Database.CountExecutionAsync());
        Assert.Equal(2, await Database.CountIdempotencyAsync());
        Assert.Equal(2, await Database.CountAuditAsync());
        Assert.Equal(2, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task ParentBinding_RequiresAuthorizedVisibleParent_AndInjectsForeignKey()
    {
        await SeedWriteApplicationAsync();
        await SavePolicyAsync(WriteApplication, "w_parent", SalesOperatorRole, RecordScopeAst.CurrentDepartment());
        await SavePolicyAsync(WriteApplication, "w_child", SalesOperatorRole, RecordScopeAst.All());
        await GrantApplicationAccessAsync(WriteApplication, ViewerRole);
        await RegisterAndPublishForAppAsync(
            WriteApplication,
            "create_w_child",
            BuildCreateChildWithParentBindingDefinition("create_w_child"));

        // Seed an active parent through the explicit legacy migration window, then move it to
        // another department so the operator's current_department scope cannot see it.
        var parentId = await CreateWriteAppParentAsync("P-CROSS-DEPT");
        var otherDepartmentId = await Database.CreateDepartmentAsync("dept_write_other", "其他部门");
        await Database.SetRecordOwnerDepartmentAsync(parentId, otherDepartmentId);

        using (var crossDepartment = await ExecuteForAppAsync(
                   WriteApplication,
                   "create_w_child",
                   BuildCreateExecuteBody(
                       $$"""{ "parent_id": "{{parentId:D}}", "label": "CROSS-DEPT" }""",
                       "parent-binding-cross-dept")))
        {
            await AssertErrorAsync(crossDepartment, 403, "OPERATION_FORBIDDEN");
        }

        Assert.Equal(0, await Database.CountBusinessRecordsAsync(WriteApplication, "w_child"));
        Assert.Equal(0, await Database.CountExecutionAsync());

        // Forged / nonexistent parent UUID is rejected.
        using (var forged = await ExecuteForAppAsync(
                   WriteApplication,
                   "create_w_child",
                   BuildCreateExecuteBody(
                       $$"""{ "parent_id": "{{Guid.NewGuid():D}}", "label": "FORGED" }""",
                       "parent-binding-forged")))
        {
            await AssertErrorAsync(forged, 404, "OPERATION_TARGET_NOT_FOUND");
        }

        Assert.Equal(0, await Database.CountBusinessRecordsAsync(WriteApplication, "w_child"));

        // Principal without child entity PDP permission is rejected.
        using (var denied = await ExecuteForAppAsync(
                   WriteApplication,
                   "create_w_child",
                   BuildCreateExecuteBody(
                       $$"""{ "parent_id": "{{parentId:D}}", "label": "DENIED" }""",
                       "parent-binding-denied"),
                   DeniedApiKey))
        {
            await AssertErrorAsync(denied, 403, "OPERATION_FORBIDDEN");
        }

        // Restore ownership to the operator's active department -> authorized binding succeeds.
        await Database.SetRecordOwnerDepartmentAsync(parentId, DepartmentId);
        using (var allowed = await ExecuteForAppAsync(
                   WriteApplication,
                   "create_w_child",
                   BuildCreateExecuteBody(
                       $$"""{ "parent_id": "{{parentId:D}}", "label": "ALLOWED" }""",
                       "parent-binding-allowed")))
        {
            Assert.Equal(200, (int)allowed.StatusCode);
            var json = await ReadJsonAsync(allowed);
            Assert.Equal("Succeeded", json.GetProperty("status").GetString());
            var childId = json.GetProperty("output").GetProperty("record_id").GetGuid();
            Assert.Equal(parentId, json.GetProperty("output").GetProperty("data").GetProperty("parent_id").GetGuid());

            var child = await Database.GetRecordStateAsync(childId);
            Assert.NotNull(child);
            using var data = JsonDocument.Parse(child!.DataJson);
            Assert.Equal(parentId, data.RootElement.GetProperty("parent_id").GetGuid());
            Assert.Equal("ALLOWED", data.RootElement.GetProperty("label").GetString());
        }

        Assert.Equal(1, await Database.CountBusinessRecordsAsync(WriteApplication, "w_child"));
    }

    [PostgresFact]
    public async Task Create_ConcurrentSameIdempotencyKey_OnlyOneRecordIsCreated()
    {
        await SavePolicyAsync(SalesDemoApplication, "customer", SalesOperatorRole, RecordScopeAst.All());
        await RegisterAndPublishForAppAsync(SalesDemoApplication, "create_customer", BuildCreateCustomerDefinition("create_customer"));

        var body = BuildCreateExecuteBody(
            """{ "customer_code": "C-CONCURRENT-1", "name": "并发创建" }""",
            "create-concurrent-key-1");
        var tasks = Enumerable.Range(0, 8)
            .Select(_ => ExecuteForAppAsync(SalesDemoApplication, "create_customer", body))
            .ToArray();
        var responses = await Task.WhenAll(tasks);

        var succeededRecordIds = new HashSet<Guid>();
        var executionIds = new HashSet<Guid>();
        var nonReplayed = 0;
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.Equal(200, (int)response.StatusCode);
                var json = await ReadJsonAsync(response);
                var status = json.GetProperty("status").GetString();
                Assert.Contains(status, new[] { "Succeeded", "InProgress" });
                if (status == "Succeeded")
                {
                    executionIds.Add(json.GetProperty("execution_id").GetGuid());
                    succeededRecordIds.Add(json.GetProperty("output").GetProperty("record_id").GetGuid());
                }

                if (!json.GetProperty("idempotency_replayed").GetBoolean())
                {
                    nonReplayed++;
                }
            }
        }

        Assert.Single(executionIds);
        Assert.Single(succeededRecordIds);
        Assert.Equal(1, nonReplayed);
        Assert.Equal(2, await Database.CountBusinessRecordsAsync(SalesDemoApplication, "customer"));
        Assert.Equal(1, await Database.CountExecutionAsync());
        Assert.Equal(1, await Database.CountIdempotencyAsync());
        Assert.Equal(1, await Database.CountAuditAsync());
        Assert.Equal(1, await Database.CountOutboxAsync());
    }

    [PostgresFact]
    public async Task LegacyCrudWriteEndpoints_DisabledByDefault_AndReadEndpointsStillWork()
    {
        await using var strictFactory = new OperationApiFactory(
            Database.ConnectionString,
            DefaultApiKey,
            DefaultOperatorId);
        using var strictClient = strictFactory.CreateClient();

        async Task<HttpResponseMessage> SendStrictAsync(
            HttpMethod method,
            string path,
            string? json = null,
            string? apiKey = RuntimeWriterApiKey,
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
            return await strictClient.SendAsync(request);
        }

        var recordsPath = $"/api/v1/runtime/applications/{SalesDemoApplication}/entities/customer/records";
        using (var create = await SendStrictAsync(
                   HttpMethod.Post,
                   recordsPath,
                   """{ "data": { "customer_code": "C-LEGACY", "name": "旧入口" } }"""))
        {
            await AssertErrorAsync(create, 403, "LEGACY_WRITE_DISABLED");
        }

        using (var update = await SendStrictAsync(
                   HttpMethod.Patch,
                   $"{recordsPath}/{CustomerId:D}",
                   """{ "data": { "name": "旧入口修改" } }""",
                   configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\"")))
        {
            await AssertErrorAsync(update, 403, "LEGACY_WRITE_DISABLED");
        }

        using (var delete = await SendStrictAsync(
                   HttpMethod.Delete,
                   $"{recordsPath}/{CustomerId:D}",
                   configure: request => request.Headers.TryAddWithoutValidation("If-Match", "\"1\"")))
        {
            await AssertErrorAsync(delete, 403, "LEGACY_WRITE_DISABLED");
        }

        var linksPath = $"/api/v1/runtime/applications/{SalesDemoApplication}/relationships/customer_orders/links";
        using (var createLink = await SendStrictAsync(
                   HttpMethod.Post,
                   linksPath,
                   $$"""{ "source_record_id": "{{CustomerId:D}}", "target_record_id": "{{OrderId:D}}" }"""))
        {
            await AssertErrorAsync(createLink, 403, "LEGACY_WRITE_DISABLED");
        }

        using (var deleteLink = await SendStrictAsync(
                   HttpMethod.Delete,
                   $"{linksPath}?source_record_id={CustomerId:D}&target_record_id={OrderId:D}"))
        {
            await AssertErrorAsync(deleteLink, 403, "LEGACY_WRITE_DISABLED");
        }

        // Read endpoints remain available (record GET and a many_to_many relation list).
        await SavePolicyAsync(SalesDemoApplication, "customer", SalesOperatorRole, RecordScopeAst.All());
        using (var get = await SendStrictAsync(HttpMethod.Get, $"{recordsPath}/{CustomerId:D}"))
        {
            Assert.Equal(200, (int)get.StatusCode);
            var json = await ReadJsonAsync(get);
            Assert.Equal(CustomerId, json.GetProperty("id").GetGuid());
        }

        await SeedRelationApplicationAsync();
        await SavePolicyAsync("rel_app", "rel_article", SalesOperatorRole, RecordScopeAst.All());
        await SavePolicyAsync("rel_app", "rel_tag", SalesOperatorRole, RecordScopeAst.All());
        var articleId = await CreateLegacyRecordAsync("rel_app", "rel_article", """{ "title": "文章" }""");
        var tagId = await CreateLegacyRecordAsync("rel_app", "rel_tag", """{ "name": "标签" }""");
        using (var listLinks = await SendStrictAsync(
                   HttpMethod.Get,
                   $"/api/v1/runtime/applications/rel_app/relationships/rel_article_tags/links?source_record_id={articleId:D}"))
        {
            Assert.Equal(200, (int)listLinks.StatusCode);
            var body = await ReadJsonAsync(listLinks);
            Assert.Equal(JsonValueKind.Array, body.ValueKind);
            Assert.Equal(0, body.GetArrayLength());
        }

        Assert.NotEqual(Guid.Empty, tagId);

        var state = await Database.GetRecordStateAsync(CustomerId);
        Assert.NotNull(state);
        Assert.Equal(1, state!.Version);
    }

    private async Task SeedRelationApplicationAsync()
    {
        var documents = new[]
        {
            """
            {
              "definition_id": "rel_app",
              "definition_type": "application",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "rel_app",
              "name": "关系测试应用",
              "content": {
                "code": "rel_app",
                "display_name": "关系测试应用",
                "settings": {
                  "default_currency": "CNY",
                  "timezone": "Asia/Shanghai",
                  "default_language": "zh-CN"
                },
                "definition_references": {
                  "entities": ["rel_article", "rel_tag", "rel_article_tag"],
                  "relationships": ["rel_article_tags"]
                }
              }
            }
            """,
            """
            {
              "definition_id": "rel_article",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "rel_app",
              "name": "文章",
              "content": {
                "code": "RelArticle",
                "identity": { "strategy": "uuid" },
                "fields": [
                  { "field_id": "title", "name": "标题", "type": "string", "required": true }
                ]
              }
            }
            """,
            """
            {
              "definition_id": "rel_tag",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "rel_app",
              "name": "标签",
              "content": {
                "code": "RelTag",
                "identity": { "strategy": "uuid" },
                "fields": [
                  { "field_id": "name", "name": "名称", "type": "string", "required": true }
                ]
              }
            }
            """,
            """
            {
              "definition_id": "rel_article_tag",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "rel_app",
              "name": "文章标签关联",
              "content": {
                "code": "RelArticleTag",
                "identity": { "strategy": "uuid" },
                "fields": [
                  {
                    "field_id": "article_id",
                    "name": "文章",
                    "type": "reference",
                    "required": true,
                    "type_config": { "target_entity_id": "rel_article" }
                  },
                  {
                    "field_id": "tag_id",
                    "name": "标签",
                    "type": "reference",
                    "required": true,
                    "type_config": { "target_entity_id": "rel_tag" }
                  }
                ]
              }
            }
            """,
            """
            {
              "definition_id": "rel_article_tags",
              "definition_type": "relationship",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "rel_app",
              "name": "文章标签关系",
              "content": {
                "relationship_type": "many_to_many",
                "source": { "entity_id": "rel_article" },
                "target": { "entity_id": "rel_tag" },
                "mapping": {
                  "junction_entity_id": "rel_article_tag",
                  "source_field_id": "article_id",
                  "target_field_id": "tag_id"
                },
                "ownership": "independent",
                "lifecycle": { "delete_policy": "restrict" }
              }
            }
            """
        };

        var body = "[" + string.Join(",", documents) + "]";
        using var import = await SendAsync(HttpMethod.Post, "/api/v1/management/packages/import", body);
        Assert.Equal(201, (int)import.StatusCode);

        foreach (var (type, id) in new[]
                 {
                     ("entity", "rel_article"),
                     ("entity", "rel_tag"),
                     ("entity", "rel_article_tag"),
                     ("relationship", "rel_article_tags")
                 })
        {
            using var publish = await SendAsync(
                HttpMethod.Post,
                $"/api/v1/management/definitions/rel_app/{type}/{id}/publish");
            Assert.Equal(200, (int)publish.StatusCode);
        }
    }

    private Task<Guid> CreateLegacyRecordAsync(string applicationCode, string entityCode, string dataJson) =>
        SeedBusinessRecordAsync(applicationCode, entityCode, RuntimeWriterId, dataJson);

    private async Task SeedWriteApplicationAsync(string deletePolicy = "cascade", bool parentReferenceRequired = true)
    {
        var documents = new[]
        {
            """
            {
              "definition_id": "write_app",
              "definition_type": "application",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "write_app",
              "name": "写入模型测试应用",
              "content": {
                "code": "write_app",
                "display_name": "写入模型测试应用",
                "settings": {
                  "default_currency": "CNY",
                  "timezone": "Asia/Shanghai",
                  "default_language": "zh-CN"
                },
                "definition_references": {
                  "entities": ["w_parent", "w_child"],
                  "relationships": ["w_parent_children"]
                }
              }
            }
            """,
            """
            {
              "definition_id": "w_parent",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "write_app",
              "name": "写入父实体",
              "content": {
                "code": "WParent",
                "identity": { "strategy": "uuid" },
                "fields": [
                  { "field_id": "title", "name": "标题", "type": "string", "required": true }
                ]
              }
            }
            """,
            $$"""
            {
              "definition_id": "w_child",
              "definition_type": "entity",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "write_app",
              "name": "写入子实体",
              "content": {
                "code": "WChild",
                "identity": { "strategy": "uuid" },
                "fields": [
                  {
                    "field_id": "parent_id",
                    "name": "父记录",
                    "type": "reference",
                    "required": {{parentReferenceRequired.ToString().ToLowerInvariant()}},
                    "type_config": { "target_entity_id": "w_parent" }
                  },
                  { "field_id": "label", "name": "标签", "type": "string", "required": true }
                ]
              }
            }
            """,
            $$"""
            {
              "definition_id": "w_parent_children",
              "definition_type": "relationship",
              "schema_version": "1.0.0",
              "definition_version": 1,
              "application_id": "write_app",
              "name": "写入父子关系",
              "content": {
                "relationship_type": "one_to_many",
                "source": { "entity_id": "w_parent" },
                "target": { "entity_id": "w_child" },
                "mapping": { "source_key": "id", "target_field_id": "parent_id" },
                "ownership": "aggregate_child",
                "lifecycle": { "delete_policy": "{{deletePolicy}}" }
              }
            }
            """
        };

        var body = "[" + string.Join(",", documents) + "]";
        using var import = await SendAsync(HttpMethod.Post, "/api/v1/management/packages/import", body);
        Assert.Equal(201, (int)import.StatusCode);

        foreach (var (type, id) in new[]
                 {
                     ("entity", "w_parent"),
                     ("entity", "w_child"),
                     ("relationship", "w_parent_children")
                 })
        {
            using var publish = await SendAsync(
                HttpMethod.Post,
                $"/api/v1/management/definitions/{WriteApplication}/{type}/{id}/publish");
            Assert.Equal(200, (int)publish.StatusCode);
        }
    }

    private Task<Guid> CreateWriteAppParentAsync(string title) =>
        SeedBusinessRecordAsync(
            WriteApplication,
            "w_parent",
            RuntimeWriterId,
            $$""" { "title": "{{title}}" } """);

    private async Task GrantApplicationAccessAsync(string applicationCode, string roleCode)
    {
        var applicationId = await Database.GetApplicationDbIdAsync(applicationCode)
            ?? throw new InvalidOperationException($"Application '{applicationCode}' was not seeded.");
        await Database.ExecuteSqlAsync($$"""
            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            VALUES
                (gen_random_uuid(), '{{applicationId:D}}', 'application', '{{applicationCode}}', 'access', 'permit',
                 'role', '{{roleCode}}', 'global', NULL, 'active')
            ON CONFLICT DO NOTHING;

            INSERT INTO auth.resource_policy_revision (application_id, revision)
            VALUES ('{{applicationId:D}}', 1)
            ON CONFLICT (application_id) DO UPDATE
            SET revision = auth.resource_policy_revision.revision + 1,
                updated_at = now();
            """);
    }

    private async Task SavePolicyAsync(
        string applicationCode,
        string entityCode,
        string roleCode,
        RecordScopeAst recordScope,
        Dictionary<string, FieldPolicyRule>? fieldPolicies = null)
    {
        var applicationId = await Database.GetApplicationDbIdAsync(applicationCode)
            ?? throw new InvalidOperationException($"Application '{applicationCode}' was not seeded.");
        var policy = new EntityAccessPolicy(
            Id: Guid.NewGuid(),
            ApplicationId: applicationId,
            EntityCode: entityCode,
            RoleCode: roleCode,
            Effect: AuthorizationContractConstants.EffectPermit,
            RecordScope: recordScope,
            FieldPolicies: fieldPolicies ?? new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            Priority: 100,
            IsActive: true);
        await Database.Policies.SavePolicyAsync(policy);

        await Database.ExecuteSqlAsync($$"""
            INSERT INTO auth.resource_policy
                (id, application_id, resource_type, resource_id, action, effect,
                 subject_type, subject_id, department_scope, department_id, status)
            VALUES
                (gen_random_uuid(), '{{applicationId:D}}', 'application', '{{applicationCode}}', 'access', 'permit',
                 'role', '{{roleCode}}', 'global', NULL, 'active')
            ON CONFLICT DO NOTHING;

            INSERT INTO auth.resource_policy_revision (application_id, revision)
            VALUES ('{{applicationId:D}}', 1)
            ON CONFLICT (application_id) DO UPDATE
            SET revision = auth.resource_policy_revision.revision + 1,
                updated_at = now();
            """);
    }

    private async Task RegisterAndPublishForAppAsync(string applicationCode, string operationId, JsonObject definition)
    {
        using (var register = await SendAsync(
                   HttpMethod.Post,
                   "/api/v1/management/operations",
                   $$"""{ "application_code": "{{applicationCode}}", "definition": {{definition.ToJsonString()}} }"""))
        {
            Assert.Equal(201, (int)register.StatusCode);
        }

        using var publish = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/management/operations/{applicationCode}/{operationId}/publish");
        Assert.Equal(200, (int)publish.StatusCode);
    }

    private Task<HttpResponseMessage> ExecuteForAppAsync(
        string applicationCode,
        string operationId,
        string bodyJson,
        string? apiKey = OperatorApiKey) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/v1/runtime/applications/{applicationCode}/operations/{operationId}/execute",
            bodyJson,
            apiKey);

    private static string BuildCreateExecuteBody(string inputJson, string? idempotencyKey)
    {
        var node = new JsonObject
        {
            ["input"] = JsonNode.Parse(inputJson)
        };
        if (idempotencyKey is not null)
        {
            node["idempotency_key"] = idempotencyKey;
        }

        return node.ToJsonString();
    }

    private static string BuildDeleteExecuteBody(Guid targetRecordId, int? expectedVersion, string? idempotencyKey)
    {
        var node = new JsonObject
        {
            ["input"] = new JsonObject(),
            ["target_record_id"] = targetRecordId.ToString("D")
        };
        if (expectedVersion is { } version)
        {
            node["expected_version"] = version;
        }

        if (idempotencyKey is not null)
        {
            node["idempotency_key"] = idempotencyKey;
        }

        return node.ToJsonString();
    }

    private static JsonObject BuildCreateCustomerDefinition(string operationId) =>
        new()
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "create",
            ["version"] = 1,
            ["name"] = "创建客户",
            ["description"] = null,
            ["target"] = new JsonObject { ["entity_id"] = "customer" },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("customer_code", "name"),
                ["properties"] = new JsonObject
                {
                    ["customer_code"] = new JsonObject { ["type"] = "string" },
                    ["name"] = new JsonObject { ["type"] = "string" },
                    ["contact_phone"] = new JsonObject { ["type"] = "string" },
                    ["address"] = new JsonObject { ["type"] = "string" }
                }
            },
            ["output_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("record_id", "version", "data"),
                ["properties"] = new JsonObject
                {
                    ["record_id"] = new JsonObject { ["type"] = "string" },
                    ["version"] = new JsonObject { ["type"] = "integer" },
                    ["data"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "customer.write" },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "none" },
            ["idempotency_policy"] = new JsonObject { ["required"] = true, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray
            {
                SetField("customer_code", InputRef("customer_code")),
                SetField("name", InputRef("name"))
            },
            ["domain_events"] = new JsonArray
            {
                new JsonObject
                {
                    ["event_type"] = "customer.created",
                    ["payload_schema"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = FailurePolicy(),
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

    private static JsonObject BuildDeleteCustomerDefinition(string operationId) =>
        new()
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "delete",
            ["version"] = 1,
            ["name"] = "删除客户",
            ["description"] = null,
            ["target"] = new JsonObject { ["entity_id"] = "customer" },
            ["input_schema"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = false },
            ["output_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("record_id", "deleted"),
                ["properties"] = new JsonObject
                {
                    ["record_id"] = new JsonObject { ["type"] = "string" },
                    ["deleted"] = new JsonObject { ["type"] = "boolean" }
                }
            },
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "customer.delete" },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "version", ["field_id"] = "version" },
            ["idempotency_policy"] = new JsonObject { ["required"] = true, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray(),
            ["domain_events"] = new JsonArray
            {
                new JsonObject
                {
                    ["event_type"] = "customer.deleted",
                    ["payload_schema"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = FailurePolicy(),
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

    private static JsonObject BuildCreateParentDefinition(
        string operationId,
        bool withChildren,
        string relationshipId = "w_parent_children")
    {
        var node = new JsonObject
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "create",
            ["version"] = 1,
            ["name"] = "创建父记录",
            ["description"] = null,
            ["target"] = new JsonObject { ["entity_id"] = "w_parent" },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("title"),
                ["properties"] = new JsonObject
                {
                    ["title"] = new JsonObject { ["type"] = "string" },
                    ["items"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "object" }
                    }
                }
            },
            ["output_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = withChildren
                    ? new JsonArray("record_id", "version", "data", "children")
                    : new JsonArray("record_id", "version", "data"),
                ["properties"] = new JsonObject
                {
                    ["record_id"] = new JsonObject { ["type"] = "string" },
                    ["version"] = new JsonObject { ["type"] = "integer" },
                    ["data"] = new JsonObject { ["type"] = "object" },
                    ["children"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "w_parent.write" },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "none" },
            ["idempotency_policy"] = new JsonObject { ["required"] = true, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray
            {
                SetField("title", InputRef("title"))
            },
            ["domain_events"] = new JsonArray
            {
                new JsonObject
                {
                    ["event_type"] = "w_parent.created",
                    ["payload_schema"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = FailurePolicy(),
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

        if (withChildren)
        {
            node["child_collections"] = new JsonArray
            {
                new JsonObject
                {
                    ["relationship_id"] = relationshipId,
                    ["input_field"] = "items"
                }
            };
        }

        return node;
    }

    private static JsonObject BuildChildUpdateDefinition(string operationId) =>
        new()
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "child_update",
            ["schema_version"] = "1.0.0",
            ["capabilities"] = new JsonArray("aggregate_mutations"),
            ["version"] = 1,
            ["name"] = "更新父记录子集合",
            ["description"] = null,
            ["target"] = new JsonObject { ["entity_id"] = "w_parent" },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("order_id", "lines"),
                ["properties"] = new JsonObject
                {
                    ["order_id"] = new JsonObject { ["type"] = "string", "minLength" = 1 },
                    ["lines"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["additionalProperties"] = false,
                            ["required"] = new JsonArray("id", "version", "label"),
                            ["properties"] = new JsonObject
                            {
                                ["id"] = new JsonObject { ["type"] = "string", "minLength" = 1 },
                                ["version"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
                                ["label"] = new JsonObject { ["type"] = "string", "minLength" = 1 }
                            }
                        }
                    }
                }
            },
            ["output_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("record_id", "version", "data", "children"),
                ["properties"] = new JsonObject
                {
                    ["record_id"] = new JsonObject { ["type"] = "string" },
                    ["version"] = new JsonObject { ["type"] = "integer" },
                    ["data"] = new JsonObject { ["type"] = "object" },
                    ["children"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "w_parent.write" },
            ["parent_authorization"] = new JsonObject { ["action"] = "w_parent.write" },
            ["child_authorization"] = new JsonObject
            {
                ["create_action"] = "w_child.write",
                ["update_action"] = "w_child.write",
                ["delete_action"] = "w_child.write"
            },
            ["aggregate_mutations"] = new JsonArray
            {
                new JsonObject
                {
                    ["relationship_id"] = "w_parent_children",
                    ["input_field"] = "lines",
                    ["operation"] = "update",
                    ["id_field"] = "id",
                    ["expected_version_field"] = "version",
                    ["parent_binding"] = new JsonObject
                    {
                        ["relationship_id"] = "w_parent_children",
                        ["input_field"] = "order_id"
                    }
                }
            },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "version", ["field_id"] = "version" },
            ["idempotency_policy"] = new JsonObject { ["required"] = true, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray(),
            ["domain_events"] = new JsonArray
            {
                new JsonObject
                {
                    ["event_type"] = "w_child.updated",
                    ["payload_schema"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = FailurePolicy(),
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

    private static JsonObject BuildReplaceChildCollectionDefinition(string operationId)
    {
        var definition = BuildChildUpdateDefinition(operationId);
        definition["operation_kind"] = "replace_child_collection";
        var inputSchema = (JsonObject)definition["input_schema"]!;
        var required = (JsonArray)inputSchema["required"]!;
        for (var index = required.Count - 1; index >= 0; index--)
        {
            if (string.Equals(required[index]?.GetValue<string>(), "lines", StringComparison.Ordinal))
                required.RemoveAt(index);
        }
        var lines = (JsonObject)((JsonObject)inputSchema["properties"]!)["lines"]!;
        var itemSchema = (JsonObject)lines["items"]!;
        itemSchema["required"] = new JsonArray("item_operation", "label");
        var properties = (JsonObject)itemSchema["properties"]!;
        properties["item_operation"] = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray("create", "update")
        };
        properties["id"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 };
        properties["version"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 };
        var mutation = (JsonObject)((JsonArray)definition["aggregate_mutations"]!)[0]!;
        mutation["operation"] = "replace";
        mutation["item_operation_field"] = "item_operation";
        return definition;
    }

    private static JsonObject BuildChildDeleteDefinition(string operationId) =>
        new()
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "child_delete",
            ["schema_version"] = "1.0.0",
            ["capabilities"] = new JsonArray("aggregate_mutations"),
            ["version"] = 1,
            ["name"] = "删除父记录子集合",
            ["description"] = null,
            ["target"] = new JsonObject { ["entity_id"] = "w_parent" },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("order_id", "lines"),
                ["properties"] = new JsonObject
                {
                    ["order_id"] = new JsonObject { ["type"] = "string", "minLength" = 1 },
                    ["lines"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["additionalProperties"] = false,
                            ["required"] = new JsonArray("id", "version"),
                            ["properties"] = new JsonObject
                            {
                                ["id"] = new JsonObject { ["type"] = "string", "minLength" = 1 },
                                ["version"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 }
                            }
                        }
                    }
                }
            },
            ["output_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("record_id", "version", "data", "children"),
                ["properties"] = new JsonObject
                {
                    ["record_id"] = new JsonObject { ["type"] = "string" },
                    ["version"] = new JsonObject { ["type"] = "integer" },
                    ["data"] = new JsonObject { ["type"] = "object" },
                    ["children"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "w_parent.write" },
            ["parent_authorization"] = new JsonObject { ["action"] = "w_parent.write" },
            ["child_authorization"] = new JsonObject
            {
                ["create_action"] = "w_child.write",
                ["update_action"] = "w_child.write",
                ["delete_action"] = "w_child.write"
            },
            ["aggregate_mutations"] = new JsonArray
            {
                new JsonObject
                {
                    ["relationship_id"] = "w_parent_children",
                    ["input_field"] = "lines",
                    ["operation"] = "delete",
                    ["id_field"] = "id",
                    ["expected_version_field"] = "version",
                    ["parent_binding"] = new JsonObject
                    {
                        ["relationship_id"] = "w_parent_children",
                        ["input_field"] = "order_id"
                    }
                }
            },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "version", ["field_id"] = "version" },
            ["idempotency_policy"] = new JsonObject { ["required"] = true, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray(),
            ["domain_events"] = new JsonArray
            {
                new JsonObject
                {
                    ["event_type"] = "w_child.deleted",
                    ["payload_schema"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = FailurePolicy(),
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

    private static JsonObject BuildCreateChildWithParentBindingDefinition(string operationId) =>
        new()
        {
            ["operation_id"] = operationId,
            ["operation_kind"] = "create",
            ["version"] = 1,
            ["name"] = "创建子记录",
            ["description"] = null,
            ["target"] = new JsonObject { ["entity_id"] = "w_child" },
            ["input_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("parent_id", "label"),
                ["properties"] = new JsonObject
                {
                    ["parent_id"] = new JsonObject { ["type"] = "string" },
                    ["label"] = new JsonObject { ["type"] = "string" }
                }
            },
            ["output_schema"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("record_id", "version", "data"),
                ["properties"] = new JsonObject
                {
                    ["record_id"] = new JsonObject { ["type"] = "string" },
                    ["version"] = new JsonObject { ["type"] = "integer" },
                    ["data"] = new JsonObject { ["type"] = "object" }
                }
            },
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "w_child.create" },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject { ["mode"] = "none" },
            ["idempotency_policy"] = new JsonObject { ["required"] = true, ["retention_seconds"] = 86400 },
            ["effects"] = new JsonArray
            {
                SetField("label", InputRef("label"))
            },
            ["parent_binding"] = new JsonObject
            {
                ["relationship_id"] = "w_parent_children",
                ["input_field"] = "parent_id"
            },
            ["domain_events"] = new JsonArray(),
            ["audit_policy"] = new JsonObject { ["strong"] = true, ["sensitive_fields"] = new JsonArray() },
            ["failure_policy"] = FailurePolicy(),
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

    private static JsonObject SetField(string fieldId, JsonObject expression) =>
        new()
        {
            ["type"] = "set_field",
            ["field_id"] = fieldId,
            ["value"] = expression
        };

    private static JsonObject InputRef(string path) =>
        new()
        {
            ["kind"] = "input_ref",
            ["path"] = path
        };

    private static JsonObject FailurePolicy() =>
        new()
        {
            ["business_rejection"] = "Rejected",
            ["technical_failure"] = "Failed",
            ["outcome_unknown"] = "OutcomeUnknown",
            ["retry_on_unknown"] = false
        };
}
