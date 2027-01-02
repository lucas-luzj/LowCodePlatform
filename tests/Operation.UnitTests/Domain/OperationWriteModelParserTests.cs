using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Operation.Application.Validation;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Domain;

public sealed class OperationWriteModelParserTests
{
    private static readonly OperationDefinitionValidator Validator = OperationDefinitionValidator.CreateDefault();

    [Fact]
    public void Parse_DefaultsOperationKindToUpdate_ForLegacyDefinition()
    {
        var definition = OperationDefinitionParser.Parse(BaseDefinition(null).ToJsonString());

        Assert.Equal(OperationContractConstants.OperationKindUpdate, definition.OperationKind);
        Assert.False(definition.IsCreate);
        Assert.False(definition.IsDelete);
        Assert.Empty(definition.ChildCollections);
        Assert.Null(definition.ParentBinding);
    }

    [Fact]
    public void ValidateDocument_AcceptsCreateWithChildCollections()
    {
        var node = BaseDefinition(OperationContractConstants.OperationKindCreate);
        node["child_collections"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_items",
                ["input_field"] = "items"
            }
        };

        var validated = Validator.ValidateDocument(JsonSerializer.SerializeToElement(node));

        Assert.True(validated.Definition.IsCreate);
        var collection = Assert.Single(validated.Definition.ChildCollections);
        Assert.Equal("order_items", collection.RelationshipId);
        Assert.Equal("items", collection.InputField);
    }

    [Fact]
    public void ValidateDocument_AcceptsCreateWithParentBinding()
    {
        var node = BaseDefinition(OperationContractConstants.OperationKindCreate);
        node["parent_binding"] = new JsonObject
        {
            ["relationship_id"] = "order_items",
            ["input_field"] = "parent_id"
        };

        var validated = Validator.ValidateDocument(JsonSerializer.SerializeToElement(node));

        Assert.NotNull(validated.Definition.ParentBinding);
        Assert.Equal("order_items", validated.Definition.ParentBinding!.RelationshipId);
        Assert.Equal("parent_id", validated.Definition.ParentBinding.InputField);
    }

    [Fact]
    public void ValidateDocument_AcceptsDeleteWithoutEffects()
    {
        var node = BaseDefinition(OperationContractConstants.OperationKindDelete);

        var validated = Validator.ValidateDocument(JsonSerializer.SerializeToElement(node));

        Assert.True(validated.Definition.IsDelete);
        Assert.Empty(validated.Definition.Effects);
    }

    [Theory]
    [InlineData(OperationContractConstants.OperationKindCreate)]
    [InlineData(OperationContractConstants.OperationKindDelete)]
    public void ValidateDocument_RejectsHighRiskWriteWithoutRequiredIdempotency(string operationKind)
    {
        var node = BaseDefinition(operationKind);
        node["idempotency_policy"]!["required"] = false;

        var exception = Assert.Throws<OperationException>(
            () => Validator.ValidateDocument(JsonSerializer.SerializeToElement(node)));

        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Path == "$.idempotency_policy.required");
    }

    [Fact]
    public void ValidateDocument_RejectsCreateWithVersionConcurrency()
    {
        var node = BaseDefinition(OperationContractConstants.OperationKindCreate);
        node["concurrency_policy"] = new JsonObject { ["mode"] = "version", ["field_id"] = "version" };

        var exception = Assert.Throws<OperationException>(
            () => Validator.ValidateDocument(JsonSerializer.SerializeToElement(node)));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
    }

    [Fact]
    public void ValidateDocument_RejectsCreateWithoutEffects()
    {
        var node = BaseDefinition(OperationContractConstants.OperationKindCreate);
        node["effects"] = new JsonArray();

        var exception = Assert.Throws<OperationException>(
            () => Validator.ValidateDocument(JsonSerializer.SerializeToElement(node)));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
    }

    [Fact]
    public void ValidateDocument_RejectsDeleteWithEffects()
    {
        var node = BaseDefinition(OperationContractConstants.OperationKindDelete);
        node["effects"] = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "set_field",
                ["field_id"] = "customer_code",
                ["value"] = new JsonObject { ["kind"] = "literal", ["value"] = "x" }
            }
        };

        var exception = Assert.Throws<OperationException>(
            () => Validator.ValidateDocument(JsonSerializer.SerializeToElement(node)));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
    }

    [Fact]
    public void Parse_RejectsChildCollectionsAndParentBindingOnUpdate()
    {
        var withChildren = BaseDefinition(null);
        withChildren["child_collections"] = new JsonArray
        {
            new JsonObject { ["relationship_id"] = "order_items", ["input_field"] = "items" }
        };
        var exception = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(withChildren.ToJsonString()));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);

        var withBinding = BaseDefinition(null);
        withBinding["parent_binding"] = new JsonObject { ["relationship_id"] = "order_items", ["input_field"] = "parent_id" };
        var bindingException = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(withBinding.ToJsonString()));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, bindingException.Code);
    }

    [Fact]
    public void Parse_RejectsInvalidRelationshipIdInputFieldAndDuplicateRelationship()
    {
        var node = BaseDefinition(OperationContractConstants.OperationKindCreate);
        node["child_collections"] = new JsonArray
        {
            new JsonObject { ["relationship_id"] = "Bad Relationship", ["input_field"] = "Bad-Field" },
            new JsonObject { ["relationship_id"] = "order_items", ["input_field"] = "items" },
            new JsonObject { ["relationship_id"] = "order_items", ["input_field"] = "other_items" }
        };

        var exception = Assert.Throws<OperationException>(() => OperationDefinitionParser.Parse(node.ToJsonString()));
        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.child_collections[0].relationship_id");
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.child_collections[0].input_field");
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.child_collections[2].relationship_id");
    }

    [Fact]
    public void Parse_AcceptsFrozenWorkflowStartAndTaskActionDefinitions()
    {
        var start = BaseDefinition(null);
        start["operation_kind"] = OperationContractConstants.OperationKindWorkflowStart;
        start["schema_version"] = OperationContractConstants.SchemaVersion;
        start["capabilities"] = new JsonArray("workflow_actions");
        start["workflow_binding"] = new JsonObject
        {
            ["workflow_id"] = "sales_approval",
            ["workflow_version"] = 2
        };
        start["idempotency_policy"]!["required"] = true;
        start["effects"] = new JsonArray();

        var taskAction = BaseDefinition(null);
        taskAction["operation_kind"] = OperationContractConstants.OperationKindWorkflowTaskAction;
        taskAction["schema_version"] = OperationContractConstants.SchemaVersion;
        taskAction["capabilities"] = new JsonArray("workflow_actions");
        taskAction["workflow_binding"] = new JsonObject
        {
            ["workflow_id"] = "sales_approval",
            ["workflow_version"] = 2,
            ["action"] = "complete"
        };
        taskAction["idempotency_policy"]!["required"] = true;
        taskAction["effects"] = new JsonArray();

        var parsedStart = OperationDefinitionParser.Parse(start.ToJsonString());
        var parsedTaskAction = OperationDefinitionParser.Parse(taskAction.ToJsonString());

        Assert.Equal(OperationContractConstants.OperationKindWorkflowStart, parsedStart.OperationKind);
        Assert.Equal(2, parsedStart.WorkflowBinding!.WorkflowVersion);
        Assert.Equal(OperationContractConstants.OperationKindWorkflowTaskAction, parsedTaskAction.OperationKind);
        Assert.Equal("complete", parsedTaskAction.WorkflowBinding!.Action);
    }

    [Fact]
    public void Parse_AcceptsBusinessActionWithFixedBepVersion()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = OperationContractConstants.OperationKindBusinessAction;
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("business_action");
        node["business_action"] = new JsonObject
        {
            ["action_binding"] = new JsonObject
            {
                ["type"] = "bep",
                ["bep_id"] = "approve_order",
                ["bep_version"] = 3
            },
            ["failure_policy"] = "fail"
        };
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();

        var parsed = OperationDefinitionParser.Parse(node.ToJsonString());

        Assert.Equal(OperationContractConstants.OperationKindBusinessAction, parsed.OperationKind);
        Assert.Equal("bep", parsed.BusinessAction!.ActionBinding.Type);
        Assert.Equal(3, parsed.BusinessAction.ActionBinding.BepVersion);
    }

    [Fact]
    public void Parse_AcceptsOperationSequenceWithExplicitStepMappings()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = OperationContractConstants.OperationKindBusinessAction;
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("business_action");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["business_action"] = new JsonObject
        {
            ["failure_policy"] = "fail",
            ["action_binding"] = new JsonObject
            {
                ["type"] = "operation_sequence",
                ["steps"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["step_id"] = "create_order",
                        ["operation_id"] = "create_order",
                        ["version"] = 1,
                        ["input_mapping"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["target_pointer"] = "/customer_id",
                                ["source"] = new JsonObject { ["kind"] = "input_ref", ["pointer"] = "/customer_id" }
                            }
                        },
                        ["output_projection"] = new JsonArray
                        {
                            new JsonObject { ["output_key"] = "record_id", ["source_pointer"] = "/record_id" }
                        }
                    },
                    new JsonObject
                    {
                        ["step_id"] = "create_line",
                        ["operation_id"] = "create_order_line",
                        ["version"] = 2,
                        ["input_mapping"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["target_pointer"] = "/order_id",
                                ["source"] = new JsonObject
                                {
                                    ["kind"] = "step_output_ref",
                                    ["step_id"] = "create_order",
                                    ["pointer"] = "/record_id"
                                }
                            }
                        },
                        ["output_projection"] = new JsonArray()
                    }
                }
            }
        };

        var parsed = OperationDefinitionParser.Parse(node.ToJsonString());

        var steps = parsed.BusinessAction!.ActionBinding.Steps!;
        Assert.Equal(2, steps.Count);
        Assert.Equal("create_order", steps[0].StepId);
        Assert.Equal("create_order_line", steps[1].OperationId);
        Assert.Equal("step_output_ref", steps[1].InputMapping[0].Source.Kind);
    }

    [Fact]
    public void Parse_RejectsSequenceReferenceToUnprojectedStepOutput()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = OperationContractConstants.OperationKindBusinessAction;
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("business_action");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["business_action"] = new JsonObject
        {
            ["failure_policy"] = "fail",
            ["action_binding"] = new JsonObject
            {
                ["type"] = "operation_sequence",
                ["steps"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["step_id"] = "first",
                        ["operation_id"] = "create_order",
                        ["version"] = 1,
                        ["input_mapping"] = new JsonArray(),
                        ["output_projection"] = new JsonArray
                        {
                            new JsonObject { ["output_key"] = "record_id", ["source_pointer"] = "/record_id" }
                        }
                    },
                    new JsonObject
                    {
                        ["step_id"] = "second",
                        ["operation_id"] = "create_order_line",
                        ["version"] = 1,
                        ["input_mapping"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["target_pointer"] = "/order_id",
                                ["source"] = new JsonObject
                                {
                                    ["kind"] = "step_output_ref",
                                    ["step_id"] = "first",
                                    ["pointer"] = "/private_field"
                                }
                            }
                        },
                        ["output_projection"] = new JsonArray()
                    }
                }
            }
        };

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Path == "$.business_action.action_binding.steps[1].input_mapping[0].source.pointer");
    }

    [Fact]
    public void Parse_AcceptsCompensationMappingFromItsOwnStepOutput()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = OperationContractConstants.OperationKindBusinessAction;
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("business_action");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["compensation_policy"] = new JsonObject
        {
            ["mode"] = "compensating_operation",
            ["compensation_operation_id"] = "cancel_order"
        };
        node["business_action"] = new JsonObject
        {
            ["failure_policy"] = "compensate",
            ["action_binding"] = new JsonObject
            {
                ["type"] = "operation_sequence",
                ["steps"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["step_id"] = "create_order",
                        ["operation_id"] = "create_order",
                        ["version"] = 1,
                        ["input_mapping"] = new JsonArray(),
                        ["output_projection"] = new JsonArray
                        {
                            new JsonObject { ["output_key"] = "record_id", ["source_pointer"] = "/record_id" }
                        },
                        ["compensation"] = new JsonObject
                        {
                            ["operation_id"] = "cancel_order",
                            ["version"] = 1,
                            ["input_mapping"] = new JsonArray
                            {
                                new JsonObject
                                {
                                    ["target_pointer"] = "/order_id",
                                    ["source"] = new JsonObject
                                    {
                                        ["kind"] = "step_output_ref",
                                        ["step_id"] = "create_order",
                                        ["pointer"] = "/record_id"
                                    }
                                }
                            }
                        }
                    }
                }
            }
        };

        var parsed = OperationDefinitionParser.Parse(node.ToJsonString());

        Assert.NotNull(parsed.BusinessAction!.ActionBinding.Steps![0].Compensation);
        Assert.Equal("cancel_order", parsed.BusinessAction.ActionBinding.Steps[0].Compensation!.OperationId);
    }

    [Fact]
    public void Parse_RejectsOperationSequenceAboveSixteenSteps()
    {
        var steps = new JsonArray();
        for (var index = 0; index < OperationContractConstants.OperationSequenceMaxSteps + 1; index++)
        {
            steps.Add(new JsonObject
            {
                ["step_id"] = "step_" + index,
                ["operation_id"] = "create_order",
                ["version"] = 1,
                ["input_mapping"] = new JsonArray(),
                ["output_projection"] = new JsonArray()
            });
        }

        var node = BaseDefinition(null);
        node["operation_kind"] = OperationContractConstants.OperationKindBusinessAction;
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("business_action");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["business_action"] = new JsonObject
        {
            ["failure_policy"] = "fail",
            ["action_binding"] = new JsonObject { ["type"] = "operation_sequence", ["steps"] = steps }
        };

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Path == "$.business_action.action_binding.steps");
    }

    [Fact]
    public void Parse_RequiresCompensationForEveryStepWhenCompensatePolicyIsSelected()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = OperationContractConstants.OperationKindBusinessAction;
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("business_action");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["business_action"] = new JsonObject
        {
            ["failure_policy"] = "compensate",
            ["action_binding"] = new JsonObject
            {
                ["type"] = "operation_sequence",
                ["steps"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["step_id"] = "create_order",
                        ["operation_id"] = "create_order",
                        ["version"] = 1,
                        ["input_mapping"] = new JsonArray(),
                        ["output_projection"] = new JsonArray()
                    }
                }
            }
        };

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Path == "$.business_action.action_binding.steps[0].compensation");
    }

    [Fact]
    public void Parse_RejectsOperationSequenceForwardStepReference()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = OperationContractConstants.OperationKindBusinessAction;
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("business_action");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["business_action"] = new JsonObject
        {
            ["failure_policy"] = "fail",
            ["action_binding"] = new JsonObject
            {
                ["type"] = "operation_sequence",
                ["steps"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["step_id"] = "first",
                        ["operation_id"] = "create_order",
                        ["version"] = 1,
                        ["input_mapping"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["target_pointer"] = "/order_id",
                                ["source"] = new JsonObject
                                {
                                    ["kind"] = "step_output_ref",
                                    ["step_id"] = "later",
                                    ["pointer"] = "/record_id"
                                }
                            }
                        },
                        ["output_projection"] = new JsonArray()
                    },
                    new JsonObject
                    {
                        ["step_id"] = "later",
                        ["operation_id"] = "create_order_line",
                        ["version"] = 1,
                        ["input_mapping"] = new JsonArray(),
                        ["output_projection"] = new JsonArray()
                    }
                }
            }
        };

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Path == "$.business_action.action_binding.steps[0].input_mapping[0].source.step_id");
    }

    [Theory]
    [InlineData("workflow_start", "workflow_actions", false)]
    [InlineData("workflow_task_action", "workflow_actions", false)]
    [InlineData("business_action", "business_action", false)]
    public void Parse_RejectsActionKindsWithoutRequiredIdempotency(
        string operationKind,
        string capability,
        bool requiredIdempotency)
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = operationKind;
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray(capability);
        node["idempotency_policy"]!["required"] = requiredIdempotency;
        node["effects"] = new JsonArray();
        if (operationKind == "business_action")
        {
            node["business_action"] = new JsonObject
            {
                ["action_binding"] = new JsonObject
                {
                    ["type"] = "operation_sequence",
                    ["steps"] = new JsonArray
                    {
                        new JsonObject { ["operation_id"] = "approve_order", ["version"] = 1 }
                    }
                }
            };
        }
        else
        {
            node["workflow_binding"] = new JsonObject
            {
                ["workflow_id"] = "sales_approval",
                ["workflow_version"] = 1,
                ["action"] = operationKind == "workflow_task_action" ? "complete" : null
            };
        }

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Path == "$.idempotency_policy.required");
    }

    [Fact]
    public void Parse_RejectsDirectEffectsAndMissingCompensationPolicyOnActionDefinitions()
    {
        var workflow = BaseDefinition(null);
        workflow["operation_kind"] = OperationContractConstants.OperationKindWorkflowStart;
        workflow["schema_version"] = OperationContractConstants.SchemaVersion;
        workflow["capabilities"] = new JsonArray("workflow_actions");
        workflow["workflow_binding"] = new JsonObject { ["workflow_id"] = "sales_approval" };
        workflow["idempotency_policy"]!["required"] = true;

        var workflowException = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(workflow.ToJsonString()));
        Assert.Contains(workflowException.Diagnostics, diagnostic => diagnostic.Path == "$.effects");

        var businessAction = BaseDefinition(null);
        businessAction["operation_kind"] = OperationContractConstants.OperationKindBusinessAction;
        businessAction["schema_version"] = OperationContractConstants.SchemaVersion;
        businessAction["capabilities"] = new JsonArray("business_action");
        businessAction["business_action"] = new JsonObject
        {
            ["action_binding"] = new JsonObject
            {
                ["type"] = "operation_sequence",
                ["steps"] = new JsonArray
                {
                    new JsonObject { ["operation_id"] = "approve_order", ["version"] = 1 }
                }
            },
            ["failure_policy"] = "compensate"
        };
        businessAction["idempotency_policy"]!["required"] = true;

        var businessException = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(businessAction.ToJsonString()));
        Assert.Contains(businessException.Diagnostics, diagnostic => diagnostic.Path == "$.effects");
        Assert.Contains(businessException.Diagnostics, diagnostic => diagnostic.Path == "$.compensation_policy.mode");
    }

    [Fact]
    public void Parse_RejectsActionBindingsOnCrudKinds()
    {
        var node = BaseDefinition(null);
        node["workflow_binding"] = new JsonObject { ["workflow_id"] = "sales_approval" };

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
    }

    [Fact]
    public void Parse_RejectsEmptyAggregateMutationsOnCrudKinds()
    {
        var node = BaseDefinition(null);
        node["capabilities"] = new JsonArray("aggregate_mutations");
        ConfigureAggregateInputSchema(node);
        node["aggregate_mutations"] = new JsonArray();

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.aggregate_mutations");
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.capabilities");
    }

    [Fact]
    public void Parse_RejectsAggregateAuthorizationDeclarationsOutsideSupportedKinds()
    {
        var parentAuthorization = BaseDefinition(null);
        parentAuthorization["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        var parentException = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(parentAuthorization.ToJsonString()));
        Assert.Contains(parentException.Diagnostics, d => d.Path == "$.parent_authorization");

        var relationshipAuthorization = BaseDefinition(null);
        relationshipAuthorization["relationship_authorization"] = new JsonObject { ["action"] = "order.link" };
        var relationshipException = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(relationshipAuthorization.ToJsonString()));
        Assert.Contains(relationshipException.Diagnostics, d => d.Path == "$.relationship_authorization");
    }

    [Fact]
    public void Parse_AcceptsFrozenAggregateChildUpdateDefinition()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = "child_update";
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("aggregate_mutations");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        var inputSchema = (JsonObject)node["input_schema"]!;
        ((JsonObject)inputSchema["properties"]!)["items"] = new JsonObject
        {
            ["type"] = "array",
            ["items"] = new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray("item_id", "item_version"),
                ["properties"] = new JsonObject
                {
                    ["item_id"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                    ["item_version"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 }
                }
            }
        };
        ((JsonArray)inputSchema["required"]!).Add("items");
        node["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        node["child_authorization"] = new JsonObject
        {
            ["create_action"] = "order_item.create",
            ["update_action"] = "order_item.update",
            ["delete_action"] = "order_item.delete"
        };
        node["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_items",
                ["input_field"] = "items",
                ["operation"] = "update",
                ["id_field"] = "item_id",
                ["expected_version_field"] = "item_version"
            }
        };

        var parsed = Validator.ValidateDocument(JsonSerializer.SerializeToElement(node)).Definition;

        Assert.Equal("child_update", parsed.OperationKind);
        var mutation = Assert.Single(parsed.AggregateMutations);
        Assert.Equal("order_items", mutation.RelationshipId);
        Assert.Equal("items", mutation.InputField);
        Assert.Equal("update", mutation.Operation);
        Assert.Equal("item_id", mutation.IdField);
        Assert.Equal("item_version", mutation.ExpectedVersionField);
        Assert.Equal("order.update", parsed.ParentAuthorization!.Action);
        Assert.Equal("order_item.create", parsed.ChildAuthorization!.CreateAction);
        Assert.Equal("order_item.update", parsed.ChildAuthorization.UpdateAction);
        Assert.Equal("order_item.delete", parsed.ChildAuthorization.DeleteAction);
    }

    [Fact]
    public void ValidateDocument_RejectsAggregateMutationWithoutChildIdentityAtSchemaBoundary()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = "child_update";
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("aggregate_mutations");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        node["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        node["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_lines",
                ["input_field"] = "lines",
                ["operation"] = "update"
            }
        };

        var exception = Assert.Throws<OperationException>(
            () => Validator.ValidateDocument(JsonSerializer.SerializeToElement(node)));

        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, d => d.Path?.Contains("aggregate_mutations", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void Parse_RejectsOptionalOrNonArrayAggregateInputField()
    {
        var optionalInput = BaseDefinition(null);
        optionalInput["operation_kind"] = "child_update";
        optionalInput["schema_version"] = OperationContractConstants.SchemaVersion;
        optionalInput["capabilities"] = new JsonArray("aggregate_mutations");
        optionalInput["idempotency_policy"]!["required"] = true;
        optionalInput["effects"] = new JsonArray();
        optionalInput["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        optionalInput["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        ConfigureAggregateInputSchema(optionalInput);
        var optionalRequired = (JsonArray)optionalInput["input_schema"]!["required"]!;
        optionalRequired.RemoveAt(optionalRequired.Count - 1);
        optionalInput["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_lines",
                ["input_field"] = "items",
                ["operation"] = "update",
                ["id_field"] = "item_id",
                ["expected_version_field"] = "item_version"
            }
        };

        var optionalException = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(optionalInput.ToJsonString()));
        Assert.Contains(optionalException.Diagnostics, d => d.Path == "$.input_schema.required");

        var nonArrayInput = BaseDefinition(null);
        nonArrayInput["operation_kind"] = "child_update";
        nonArrayInput["schema_version"] = OperationContractConstants.SchemaVersion;
        nonArrayInput["capabilities"] = new JsonArray("aggregate_mutations");
        nonArrayInput["idempotency_policy"]!["required"] = true;
        nonArrayInput["effects"] = new JsonArray();
        nonArrayInput["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        nonArrayInput["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        ConfigureAggregateInputSchema(nonArrayInput);
        ((JsonObject)((JsonObject)nonArrayInput["input_schema"]!["properties"]!)["items"]!)["type"] = "string";
        nonArrayInput["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_lines",
                ["input_field"] = "items",
                ["operation"] = "update",
                ["id_field"] = "item_id",
                ["expected_version_field"] = "item_version"
            }
        };

        var nonArrayException = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(nonArrayInput.ToJsonString()));
        Assert.Contains(nonArrayException.Diagnostics, d => d.Path == "$.input_schema.properties.items");
    }

    [Fact]
    public void Parse_RejectsAggregateItemVersionWithWrongInputSchemaType()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = "child_update";
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("aggregate_mutations");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        node["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        ConfigureAggregateInputSchema(node);
        var inputProperties = (JsonObject)node["input_schema"]!["properties"]!;
        var items = (JsonObject)inputProperties["items"]!;
        var itemProperties = (JsonObject)items["items"]!["properties"]!;
        ((JsonObject)itemProperties["item_version"]!)["type"] = "string";
        node["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_lines",
                ["input_field"] = "items",
                ["operation"] = "update",
                ["id_field"] = "item_id",
                ["expected_version_field"] = "item_version"
            }
        };

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Contains(exception.Diagnostics, d =>
            d.Path == "$.input_schema.properties.items.items.properties.item_version");
    }

    [Fact]
    public void Parse_AcceptsReplaceCollectionWithExplicitItemOperations()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = OperationContractConstants.OperationKindReplaceChildCollection;
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("aggregate_mutations");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        node["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        ConfigureAggregateInputSchema(node);
        var requiredInputFields = (JsonArray)node["input_schema"]!["required"]!;
        for (var requiredIndex = requiredInputFields.Count - 1; requiredIndex >= 0; requiredIndex--)
        {
            if (string.Equals(requiredInputFields[requiredIndex]?.GetValue<string>(), "items", StringComparison.Ordinal))
                requiredInputFields.RemoveAt(requiredIndex);
        }
        var itemSchema = (JsonObject)((JsonObject)node["input_schema"]!["properties"]!)["items"]!["items"]!;
        var itemProperties = (JsonObject)itemSchema["properties"]!;
        itemSchema["required"] = new JsonArray("item_operation");
        itemProperties["item_operation"] = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray("create", "update")
        };
        itemSchema["required"]!.AsArray().Add("name");
        node["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_lines",
                ["input_field"] = "items",
                ["operation"] = "replace",
                ["item_operation_field"] = "item_operation",
                ["id_field"] = "item_id",
                ["expected_version_field"] = "item_version"
            }
        };

        var parsed = Validator.ValidateDocument(JsonSerializer.SerializeToElement(node)).Definition;

        var mutation = Assert.Single(parsed.AggregateMutations);
        Assert.Equal(OperationContractConstants.OperationKindReplaceChildCollection, parsed.OperationKind);
        Assert.Equal("replace", mutation.Operation);
        Assert.Equal("item_operation", mutation.ItemOperationField);
        Assert.Equal("item_id", mutation.IdField);
        Assert.Equal("item_version", mutation.ExpectedVersionField);
    }

    [Fact]
    public void Parse_RejectsReplaceCollectionWithoutRequiredItemOperationSelector()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = OperationContractConstants.OperationKindReplaceChildCollection;
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("aggregate_mutations");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        node["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        ConfigureAggregateInputSchema(node);
        node["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_lines",
                ["input_field"] = "items",
                ["operation"] = "replace",
                ["id_field"] = "item_id",
                ["expected_version_field"] = "item_version"
            }
        };

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Path == "$.aggregate_mutations[0].item_operation_field");
    }

    [Fact]
    public void Parse_RejectsReplaceCollectionClientDeleteModeOverride()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = OperationContractConstants.OperationKindReplaceChildCollection;
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("aggregate_mutations");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        node["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        ConfigureAggregateInputSchema(node);
        var itemSchema = (JsonObject)((JsonObject)node["input_schema"]!["properties"]!)["items"]!["items"]!;
        itemSchema["required"] = new JsonArray("item_operation");
        var itemProperties = (JsonObject)itemSchema["properties"]!;
        itemProperties["item_operation"] = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray("create", "update")
        };
        node["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_lines",
                ["input_field"] = "items",
                ["operation"] = "replace",
                ["item_operation_field"] = "item_operation",
                ["id_field"] = "item_id",
                ["expected_version_field"] = "item_version",
                ["delete_mode"] = "cascade"
            }
        };

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Contains(exception.Diagnostics, diagnostic =>
            diagnostic.Path == "$.aggregate_mutations[0].delete_mode");
    }

    [Fact]
    public void Parse_RejectsAggregateParentBindingForDifferentRelationship()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = "replace_child_collection";
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("aggregate_mutations");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        node["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        node["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_lines",
                ["input_field"] = "lines",
                ["operation"] = "create",
                ["parent_binding"] = new JsonObject
                {
                    ["relationship_id"] = "other_relationship",
                    ["input_field"] = "parent_id"
                }
            }
        };

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Contains(exception.Diagnostics, d => d.Path == "$.aggregate_mutations[0].parent_binding.relationship_id");
    }

    [Fact]
    public void Parse_RejectsAggregateKindMismatchAndMissingChildVersionIdentity()
    {
        var wrongKind = BaseDefinition(null);
        wrongKind["operation_kind"] = "child_update";
        wrongKind["schema_version"] = OperationContractConstants.SchemaVersion;
        wrongKind["capabilities"] = new JsonArray("aggregate_mutations");
        wrongKind["idempotency_policy"]!["required"] = true;
        wrongKind["effects"] = new JsonArray();
        wrongKind["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        wrongKind["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        wrongKind["aggregate_mutations"] = new JsonArray
        {
            new JsonObject { ["relationship_id"] = "order_lines", ["input_field"] = "lines", ["operation"] = "create" }
        };

        var kindException = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(wrongKind.ToJsonString()));
        Assert.Contains(kindException.Diagnostics, d => d.Path == "$.aggregate_mutations[0].operation");

        var missingIdentity = BaseDefinition(null);
        missingIdentity["operation_kind"] = "child_update";
        missingIdentity["schema_version"] = OperationContractConstants.SchemaVersion;
        missingIdentity["capabilities"] = new JsonArray("aggregate_mutations");
        missingIdentity["idempotency_policy"]!["required"] = true;
        missingIdentity["effects"] = new JsonArray();
        missingIdentity["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        missingIdentity["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        missingIdentity["aggregate_mutations"] = new JsonArray
        {
            new JsonObject { ["relationship_id"] = "order_lines", ["input_field"] = "lines", ["operation"] = "update" }
        };

        var identityException = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(missingIdentity.ToJsonString()));
        Assert.Contains(identityException.Diagnostics, d => d.Path == "$.aggregate_mutations[0].id_field");
        Assert.Contains(identityException.Diagnostics, d => d.Path == "$.aggregate_mutations[0].expected_version_field");
    }

    [Fact]
    public void Parse_RejectsDuplicateAggregateRelationshipsAndInvalidDeleteMode()
    {
        var duplicate = BaseDefinition(null);
        duplicate["operation_kind"] = "child_update";
        duplicate["schema_version"] = OperationContractConstants.SchemaVersion;
        duplicate["capabilities"] = new JsonArray("aggregate_mutations");
        duplicate["idempotency_policy"]!["required"] = true;
        duplicate["effects"] = new JsonArray();
        duplicate["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        duplicate["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        duplicate["aggregate_mutations"] = new JsonArray
        {
            new JsonObject { ["relationship_id"] = "order_lines", ["input_field"] = "lines_a", ["operation"] = "update" },
            new JsonObject { ["relationship_id"] = "order_lines", ["input_field"] = "lines_b", ["operation"] = "update" }
        };

        var duplicateException = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(duplicate.ToJsonString()));
        Assert.Contains(duplicateException.Diagnostics, d => d.Path == "$.aggregate_mutations[1].relationship_id");

        var invalidDeleteMode = BaseDefinition(null);
        invalidDeleteMode["operation_kind"] = "child_update";
        invalidDeleteMode["schema_version"] = OperationContractConstants.SchemaVersion;
        invalidDeleteMode["capabilities"] = new JsonArray("aggregate_mutations");
        invalidDeleteMode["idempotency_policy"]!["required"] = true;
        invalidDeleteMode["effects"] = new JsonArray();
        invalidDeleteMode["parent_authorization"] = new JsonObject { ["action"] = "order.update" };
        invalidDeleteMode["child_authorization"] = new JsonObject
        {
            ["create_action"] = "line.create",
            ["update_action"] = "line.update",
            ["delete_action"] = "line.delete"
        };
        invalidDeleteMode["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_lines",
                ["input_field"] = "lines",
                ["operation"] = "update",
                ["delete_mode"] = "cascade"
            }
        };

        var deleteModeException = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(invalidDeleteMode.ToJsonString()));
        Assert.Contains(deleteModeException.Diagnostics, d => d.Path == "$.aggregate_mutations[0].delete_mode");
    }

    [Fact]
    public void Parse_RejectsAggregateChildUpdateWithoutAuthorizationActions()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = "child_update";
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["capabilities"] = new JsonArray("aggregate_mutations");
        node["idempotency_policy"]!["required"] = true;
        node["effects"] = new JsonArray();
        node["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_items",
                ["input_field"] = "items",
                ["operation"] = "update"
            }
        };

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.parent_authorization");
    }

    [Fact]
    public void Parse_RejectsAggregateChildUpdateWithoutCapabilityOrIdempotency()
    {
        var node = BaseDefinition(null);
        node["operation_kind"] = "child_update";
        node["schema_version"] = OperationContractConstants.SchemaVersion;
        node["aggregate_mutations"] = new JsonArray
        {
            new JsonObject
            {
                ["relationship_id"] = "order_items",
                ["input_field"] = "items",
                ["operation"] = "update"
            }
        };
        node["idempotency_policy"]!["required"] = false;
        node["effects"] = new JsonArray();

        var exception = Assert.Throws<OperationException>(
            () => OperationDefinitionParser.Parse(node.ToJsonString()));

        Assert.Equal(OperationErrorCodes.DefinitionInvalid, exception.Code);
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.capabilities");
        Assert.Contains(exception.Diagnostics, d => d.Path == "$.idempotency_policy.required");
    }

    private static void ConfigureAggregateInputSchema(JsonObject node)
    {
        var inputSchema = (JsonObject)node["input_schema"]!;
        var properties = (JsonObject)inputSchema["properties"]!;
        properties["items"] = new JsonObject
        {
            ["type"] = "array",
            ["items"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("item_id", "item_version"),
                ["properties"] = new JsonObject
                {
                    ["item_id"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                    ["item_version"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1 },
                    ["name"] = new JsonObject { ["type"] = "string" }
                }
            }
        };

        var required = (JsonArray)inputSchema["required"]!;
        if (!required.Any(item => item?.GetValue<string>() == "items"))
        {
            required.Add("items");
        }
    }

    private static JsonObject BaseDefinition(string? operationKind)
    {
        var isDelete = string.Equals(operationKind, OperationContractConstants.OperationKindDelete, StringComparison.Ordinal);
        var isCreate = string.Equals(operationKind, OperationContractConstants.OperationKindCreate, StringComparison.Ordinal);
        var node = new JsonObject
        {
            ["operation_id"] = "customer_write",
            ["version"] = 1,
            ["name"] = "客户写入",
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
                    ["parent_id"] = new JsonObject { ["type"] = "string" }
                }
            },
            ["output_schema"] = new JsonObject { ["type"] = "object" },
            ["preconditions"] = new JsonArray(),
            ["authorization"] = new JsonObject { ["action"] = "customer.write" },
            ["invariants"] = new JsonArray(),
            ["rules"] = new JsonArray(),
            ["state_transitions"] = new JsonArray(),
            ["transaction_policy"] = new JsonObject { ["mode"] = "single_transaction" },
            ["concurrency_policy"] = new JsonObject
            {
                ["mode"] = isCreate ? "none" : "version",
                ["field_id"] = "version"
            },
            ["idempotency_policy"] = new JsonObject { ["required"] = operationKind is OperationContractConstants.OperationKindCreate or OperationContractConstants.OperationKindDelete },
            ["effects"] = isDelete
                ? new JsonArray()
                : new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "set_field",
                        ["field_id"] = "customer_code",
                        ["value"] = new JsonObject { ["kind"] = "input_ref", ["path"] = "customer_code" }
                    },
                    new JsonObject
                    {
                        ["type"] = "set_field",
                        ["field_id"] = "name",
                        ["value"] = new JsonObject { ["kind"] = "input_ref", ["path"] = "name" }
                    }
                },
            ["domain_events"] = new JsonArray(),
            ["audit_policy"] = new JsonObject
            {
                ["strong"] = true,
                ["sensitive_fields"] = new JsonArray()
            },
            ["failure_policy"] = new JsonObject
            {
                ["business_rejection"] = "Rejected",
                ["technical_failure"] = "Failed",
                ["outcome_unknown"] = "OutcomeUnknown",
                ["retry_on_unknown"] = false
            },
            ["compensation_policy"] = new JsonObject { ["mode"] = "none" }
        };

        if (operationKind is not null)
        {
            node["operation_kind"] = operationKind;
        }

        return node;
    }
}
