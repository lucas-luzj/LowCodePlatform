using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Operation.Application.Abstractions;
using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.Contracts;
using LowCodePlatform.Operation.Domain.Operations;
using LowCodePlatform.Operation.UnitTests.TestSupport;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Services;

public sealed class OperationSequenceDefinitionResolverTests
{
    private static readonly Guid ApplicationId = Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa");
    [Fact]
    public async Task ResolveAsync_RejectsNonBusinessActionParentBeforeResolvingChildren()
    {
        var repository = new FakeDefinitionRepository();
        var resolver = new OperationSequenceDefinitionResolver(repository);
        var parent = ParentDefinition() with
        {
            OperationKind = OperationContractConstants.OperationKindUpdate
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync(
                "crm",
                ApplicationId,
                parent,
                Binding(Step("archive", "archive_customer", 2))));
    }

    [Fact]
    public async Task ResolveAsync_AcceptsStructurallyAndTypeCompatibleMappings()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2));
        var resolver = new OperationSequenceDefinitionResolver(repository);
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/customer_id",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/customer_id" }
                }
            ],
            OutputProjection =
            [
                new OperationSequenceOutputProjection { OutputKey = "archived", SourcePointer = "/archived" }
            ]
        };

        var resolved = await resolver.ResolveAsync("crm", ApplicationId, ParentDefinition(), Binding(step));

        Assert.Single(resolved);
    }

    [Fact]
    public async Task ResolveAsync_RejectsUnmappedRequiredChildInput()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, requireCustomerId: true));
        var resolver = new OperationSequenceDefinitionResolver(repository);

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync(
                "crm",
                ApplicationId,
                ParentDefinition(),
                Binding(Step("archive", "archive_customer", 2))));
    }

    [Fact]
    public async Task ResolveAsync_RejectsIncompatibleInputMappingTypes()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, inputType: "integer"));
        var resolver = new OperationSequenceDefinitionResolver(repository);
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/customer_id",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/customer_id" }
                }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync("crm", ApplicationId, ParentDefinition(), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RejectsSourceObjectThatDoesNotGuaranteeNestedRequiredProperty()
    {
        var parentInput = JsonNode.Parse("""{"type":"object","properties":{"profile":{"type":"object","properties":{"id":{"type":"string"}},"additionalProperties":false}},"required":["profile"],"additionalProperties":false}""")!;
        var childInput = JsonNode.Parse("""{"type":"object","properties":{"profile":{"type":"object","properties":{"id":{"type":"string"}},"required":["id"],"additionalProperties":false}},"required":["profile"],"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, inputSchemaOverride: childInput));
        var resolver = new OperationSequenceDefinitionResolver(repository);
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/profile",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/profile" }
                }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync("crm", ApplicationId, ParentDefinition(inputSchemaOverride: parentInput), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RejectsUnconstrainedSourceAdditionalPropertiesWhenTargetForbidsThem()
    {
        var parentInput = JsonNode.Parse("""{"type":"object","properties":{"profile":{"type":"object","properties":{"id":{"type":"string"}},"additionalProperties":true}},"required":["profile"],"additionalProperties":false}""")!;
        var childInput = JsonNode.Parse("""{"type":"object","properties":{"profile":{"type":"object","properties":{"id":{"type":"string"}},"additionalProperties":false}},"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, inputSchemaOverride: childInput));
        var resolver = new OperationSequenceDefinitionResolver(repository);
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/profile",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/profile" }
                }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync("crm", ApplicationId, ParentDefinition(inputSchemaOverride: parentInput), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_AcceptsUnconstrainedSourceWhenTargetMinimumItemsIsZero()
    {
        var parentInput = JsonNode.Parse("""{"type":"object","properties":{"items":{"type":"array","items":{"type":"string"}}},"required":["items"],"additionalProperties":false}""")!;
        var childInput = JsonNode.Parse("""{"type":"object","properties":{"items":{"type":"array","items":{"type":"string"},"minItems":0}},"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, inputSchemaOverride: childInput));
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/items",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/items" }
                }
            ]
        };

        var resolved = await new OperationSequenceDefinitionResolver(repository).ResolveAsync(
            "crm", ApplicationId, ParentDefinition(inputSchemaOverride: parentInput), Binding(step));

        Assert.Single(resolved);
    }

    [Fact]
    public async Task ResolveAsync_RejectsArraySourceWithoutGuaranteedTargetMinimumItems()
    {
        var parentInput = JsonNode.Parse("""{"type":"object","properties":{"items":{"type":"array","items":{"type":"string"}}},"required":["items"],"additionalProperties":false}""")!;
        var childInput = JsonNode.Parse("""{"type":"object","properties":{"items":{"type":"array","items":{"type":"string"},"minItems":1}},"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, inputSchemaOverride: childInput));
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/items",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/items" }
                }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            new OperationSequenceDefinitionResolver(repository).ResolveAsync(
                "crm", ApplicationId, ParentDefinition(inputSchemaOverride: parentInput), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RejectsArraySourceWithoutGuaranteedTargetMaximumItems()
    {
        var parentInput = JsonNode.Parse("""{"type":"object","properties":{"items":{"type":"array","items":{"type":"string"},"maxItems":5}},"required":["items"],"additionalProperties":false}""")!;
        var childInput = JsonNode.Parse("""{"type":"object","properties":{"items":{"type":"array","items":{"type":"string"},"maxItems":3}},"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, inputSchemaOverride: childInput));
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/items",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/items" }
                }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            new OperationSequenceDefinitionResolver(repository).ResolveAsync(
                "crm", ApplicationId, ParentDefinition(inputSchemaOverride: parentInput), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RejectsSourceArrayIndexNotGuaranteedByMinimumItems()
    {
        var parentInput = JsonNode.Parse("""{"type":"object","properties":{"items":{"type":"array","items":{"type":"object","properties":{"id":{"type":"string"}},"required":["id"],"additionalProperties":false}}},"required":["items"],"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2));
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/customer_id",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/items/0/id" }
                }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            new OperationSequenceDefinitionResolver(repository).ResolveAsync(
                "crm", ApplicationId, ParentDefinition(inputSchemaOverride: parentInput), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_AcceptsSourceArrayIndexGuaranteedByMinimumItems()
    {
        var parentInput = JsonNode.Parse("""{"type":"object","properties":{"items":{"type":"array","minItems":1,"items":{"type":"object","properties":{"id":{"type":"string"}},"required":["id"],"additionalProperties":false}}},"required":["items"],"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2));
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/customer_id",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/items/0/id" }
                }
            ]
        };

        var resolved = await new OperationSequenceDefinitionResolver(repository).ResolveAsync(
            "crm", ApplicationId, ParentDefinition(inputSchemaOverride: parentInput), Binding(step));

        Assert.Single(resolved);
    }

    [Fact]
    public async Task ResolveAsync_RejectsVersionedStepWithoutExpectedVersionMapping()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, concurrencyMode: "version"));
        var resolver = new OperationSequenceDefinitionResolver(repository);

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync(
                "crm",
                ApplicationId,
                ParentDefinition(),
                Binding(Step("archive", "archive_customer", 2))));
    }

    [Fact]
    public async Task ResolveAsync_RejectsProjectionFromOptionalChildOutputProperty()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, requireArchivedOutput: false));
        var step = Step("archive", "archive_customer", 2) with
        {
            OutputProjection =
            [
                new OperationSequenceOutputProjection { OutputKey = "archived", SourcePointer = "/archived" }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            new OperationSequenceDefinitionResolver(repository).ResolveAsync(
                "crm", ApplicationId, ParentDefinition(), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RejectsFinalProjectionIncompatibleWithParentOutputSchema()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2));
        var resolver = new OperationSequenceDefinitionResolver(repository);
        var step = Step("archive", "archive_customer", 2) with
        {
            OutputProjection =
            [
                new OperationSequenceOutputProjection { OutputKey = "archived", SourcePointer = "/archived" }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync("crm", ApplicationId, ParentDefinition(outputType: "string"), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RejectsMappingTargetsInsideArrays()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, useArrayInput: true));
        var resolver = new OperationSequenceDefinitionResolver(repository);
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/items/0/id",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/customer_id" }
                }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync("crm", ApplicationId, ParentDefinition(), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RejectsSourcePointerMissingFromParentInputSchema()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2));
        var resolver = new OperationSequenceDefinitionResolver(repository);
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/customer_id",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/missing" }
                }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync("crm", ApplicationId, ParentDefinition(), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RejectsMissingNestedRequiredChildInputProperty()
    {
        var childInput = JsonNode.Parse("""{"type":"object","properties":{"profile":{"type":"object","properties":{"id":{"type":"string"},"name":{"type":"string"}},"required":["id","name"],"additionalProperties":false}},"required":["profile"],"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, inputSchemaOverride: childInput));
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/profile/id",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/customer_id" }
                }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            new OperationSequenceDefinitionResolver(repository).ResolveAsync(
                "crm", ApplicationId, ParentDefinition(), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RejectsMissingNestedRequiredFieldInsideOptionalObject()
    {
        var childInput = JsonNode.Parse("""{"type":"object","properties":{"profile":{"type":"object","properties":{"id":{"type":"string"},"name":{"type":"string"}},"required":["id","name"],"additionalProperties":false}},"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, inputSchemaOverride: childInput));
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/profile/name",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/customer_id" }
                }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            new OperationSequenceDefinitionResolver(repository).ResolveAsync(
                "crm", ApplicationId, ParentDefinition(), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_AcceptsAllNestedRequiredChildInputPropertiesWhenMapped()
    {
        var childInput = JsonNode.Parse("""{"type":"object","properties":{"profile":{"type":"object","properties":{"id":{"type":"string"},"name":{"type":"string"}},"required":["id","name"],"additionalProperties":false}},"required":["profile"],"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, inputSchemaOverride: childInput));
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/profile/id",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/customer_id" }
                },
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/profile/name",
                    Source = new OperationSequenceValueSource { Kind = "literal", Value = Parse("\"Customer\"") }
                }
            ]
        };

        var resolved = await new OperationSequenceDefinitionResolver(repository).ResolveAsync(
            "crm", ApplicationId, ParentDefinition(), Binding(step));

        Assert.Single(resolved);
    }

    [Fact]
    public async Task ResolveAsync_RejectsOptionalSourcePropertyThatMayBeMissingAtRuntime()
    {
        var parentInput = JsonNode.Parse("""{"type":"object","properties":{"customer_id":{"type":"string"}},"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, requireCustomerId: true));
        var step = Step("archive", "archive_customer", 2) with
        {
            InputMapping =
            [
                new OperationSequenceInputMapping
                {
                    TargetPointer = "/customer_id",
                    Source = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/customer_id" }
                }
            ]
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            new OperationSequenceDefinitionResolver(repository).ResolveAsync(
                "crm", ApplicationId, ParentDefinition(inputSchemaOverride: parentInput), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RequiresCreateCompensationToMapCreatedRecordOutput()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("create_customer", 2, operationKind: "create"));
        repository.Add(CreateRecord("delete_customer", 3, operationKind: "delete"));
        var step = Step("create", "create_customer", 2) with
        {
            TargetMapping = new OperationSequenceTargetMapping
            {
                EntityId = "customer",
                RecordId = new OperationSequenceValueSource { Kind = "literal", Value = Parse("null") }
            },
            OutputProjection =
            [
                new OperationSequenceOutputProjection { OutputKey = "created_id", SourcePointer = "/id" }
            ],
            Compensation = new OperationSequenceCompensation
            {
                OperationId = "delete_customer",
                Version = 3
            }
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            new OperationSequenceDefinitionResolver(repository).ResolveAsync(
                "crm",
                ApplicationId,
                ParentDefinition(outputSchemaOverride: JsonNode.Parse("""{"type":"object","properties":{"created_id":{"type":"string"}},"required":["created_id"],"additionalProperties":false}""")),
                Binding(step)));

        step = step with
        {
            Compensation = new OperationSequenceCompensation
            {
                OperationId = "delete_customer",
                Version = 3,
                TargetMapping = new OperationSequenceTargetMapping
                {
                    EntityId = "customer",
                    RecordId = new OperationSequenceValueSource
                    {
                        Kind = "step_output_ref",
                        StepId = "create",
                        Pointer = "/created_id"
                    }
                }
            }
        };

        var resolved = await new OperationSequenceDefinitionResolver(repository).ResolveAsync(
            "crm",
            ApplicationId,
            ParentDefinition(outputSchemaOverride: JsonNode.Parse("""{"type":"object","properties":{"created_id":{"type":"string"}},"required":["created_id"],"additionalProperties":false}""")),
            Binding(step));

        Assert.Single(resolved);
    }

    [Fact]
    public async Task ResolveAsync_RejectsCreateCompensationTargetingDifferentEntity()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("create_customer", 2, operationKind: "create"));
        repository.Add(CreateRecord("delete_order", 3, operationKind: "delete", targetEntityId: "order"));
        var step = Step("create", "create_customer", 2) with
        {
            TargetMapping = new OperationSequenceTargetMapping
            {
                EntityId = "customer",
                RecordId = new OperationSequenceValueSource { Kind = "literal", Value = Parse("null") }
            },
            OutputProjection =
            [
                new OperationSequenceOutputProjection { OutputKey = "created_id", SourcePointer = "/id" }
            ],
            Compensation = new OperationSequenceCompensation
            {
                OperationId = "delete_order",
                Version = 3,
                TargetMapping = new OperationSequenceTargetMapping
                {
                    EntityId = "order",
                    RecordId = new OperationSequenceValueSource
                    {
                        Kind = "step_output_ref",
                        StepId = "create",
                        Pointer = "/created_id"
                    }
                }
            }
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            new OperationSequenceDefinitionResolver(repository).ResolveAsync(
                "crm",
                ApplicationId,
                ParentDefinition(outputSchemaOverride: JsonNode.Parse(
                    """{"type":"object","properties":{"created_id":{"type":"string"}},"required":["created_id"],"additionalProperties":false}""")),
                Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RejectsCompensationMappingFromFutureStepOutput()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2));
        repository.Add(CreateRecord("restore_customer", 4));

        var first = Step("first", "archive_customer", 2) with
        {
            OutputProjection =
            [
                new OperationSequenceOutputProjection { OutputKey = "id", SourcePointer = "/id" }
            ],
            Compensation = new OperationSequenceCompensation
            {
                OperationId = "restore_customer",
                Version = 4,
                InputMapping =
                [
                    new OperationSequenceInputMapping
                    {
                        TargetPointer = "/customer_id",
                        Source = new OperationSequenceValueSource
                        {
                            Kind = "step_output_ref",
                            StepId = "second",
                            Pointer = "/id"
                        }
                    }
                ]
            }
        };
        var second = Step("second", "archive_customer", 2) with
        {
            OutputProjection =
            [
                new OperationSequenceOutputProjection { OutputKey = "id", SourcePointer = "/id" },
                new OperationSequenceOutputProjection { OutputKey = "archived", SourcePointer = "/archived" }
            ]
        };

        var parentOutput = JsonNode.Parse("""{"type":"object","properties":{"id":{"type":"string"},"archived":{"type":"boolean"}},"required":["archived"],"additionalProperties":false}""");
        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            new OperationSequenceDefinitionResolver(repository).ResolveAsync(
                "crm",
                ApplicationId,
                ParentDefinition(outputSchemaOverride: parentOutput),
                Binding(first, second)));
    }

    [Fact]
    public async Task ResolveAsync_RequiresCreateStepToExplicitlyMapNullTargetRecord()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("create_customer", 2, operationKind: "create"));
        var resolver = new OperationSequenceDefinitionResolver(repository);

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync(
                "crm",
                ApplicationId,
                ParentDefinition(),
                Binding(Step("create", "create_customer", 2))));
    }

    [Fact]
    public async Task ResolveAsync_AcceptsCreateStepWithExplicitNullTargetMapping()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("create_customer", 2, operationKind: "create"));
        var step = Step("create", "create_customer", 2) with
        {
            TargetMapping = new OperationSequenceTargetMapping
            {
                EntityId = "customer",
                RecordId = new OperationSequenceValueSource
                {
                    Kind = "literal",
                    Value = Parse("null")
                }
            }
        };

        var resolved = await new OperationSequenceDefinitionResolver(repository).ResolveAsync(
            "crm", ApplicationId, ParentDefinition(), Binding(step));

        Assert.Single(resolved);
    }

    [Fact]
    public async Task ResolveAsync_RejectsNullableTargetRecordMappingForUpdateStep()
    {
        var parentInput = JsonNode.Parse("""{"type":"object","properties":{"record_id":{"type":["string","null"]}},"required":["record_id"],"additionalProperties":false}""")!;
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2));
        var step = Step("archive", "archive_customer", 2) with
        {
            TargetMapping = new OperationSequenceTargetMapping
            {
                EntityId = "customer",
                RecordId = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/record_id" }
            }
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            new OperationSequenceDefinitionResolver(repository).ResolveAsync(
                "crm", ApplicationId, ParentDefinition(inputSchemaOverride: parentInput), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RejectsTargetMappingForDifferentEntity()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2));
        var resolver = new OperationSequenceDefinitionResolver(repository);
        var step = Step("archive", "archive_customer", 2) with
        {
            TargetMapping = new OperationSequenceTargetMapping
            {
                EntityId = "other_entity",
                RecordId = new OperationSequenceValueSource { Kind = "input_ref", Pointer = "/customer_id" }
            }
        };

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync("crm", ApplicationId, ParentDefinition(), Binding(step)));
    }

    [Fact]
    public async Task ResolveAsync_RequestsExactPublishedVersionForEachStep()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2));
        var resolver = new OperationSequenceDefinitionResolver(repository);

        var resolved = await resolver.ResolveAsync(
            "crm",
            ApplicationId,
            ParentDefinition(),
            Binding(Step("archive", "archive_customer", 2)));

        var lookup = Assert.Single(repository.Lookups);
        Assert.Equal(("crm", "archive_customer", 2), lookup);
        var step = Assert.Single(resolved);
        Assert.Equal("archive", step.Binding.StepId);
        Assert.Equal(0, step.Order);
        Assert.Equal("archive_customer", step.Definition.OperationId);
        Assert.Equal(2, step.PublishedRecord.Version);
    }

    [Fact]
    public async Task ResolveAsync_RejectsPublishedRecordFromAnotherApplication()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2, Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb")));
        var resolver = new OperationSequenceDefinitionResolver(repository);

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync(
                "crm",
                ApplicationId,
                ParentDefinition(),
                Binding(Step("archive", "archive_customer", 2))));
    }

    [Fact]
    public async Task ResolveAsync_DoesNotFallBackWhenPinnedVersionIsUnavailable()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 1));
        var resolver = new OperationSequenceDefinitionResolver(repository);

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync(
                "crm",
                ApplicationId,
                ParentDefinition(),
                Binding(Step("archive", "archive_customer", 2))));

        Assert.Equal(("crm", "archive_customer", 2), Assert.Single(repository.Lookups));
    }

    [Fact]
    public async Task ResolveAsync_ResolvesCompensationAtItsExactPublishedVersion()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2));
        repository.Add(CreateRecord("restore_customer", 4));
        var resolver = new OperationSequenceDefinitionResolver(repository);
        var step = Step("archive", "archive_customer", 2) with
        {
            Compensation = new OperationSequenceCompensation
            {
                OperationId = "restore_customer",
                Version = 4
            }
        };

        var resolved = await resolver.ResolveAsync("crm", ApplicationId, ParentDefinition(), Binding(step));

        var item = Assert.Single(resolved);
        Assert.NotNull(item.CompensationRecord);
        Assert.NotNull(item.CompensationDefinition);
        Assert.Equal("restore_customer", item.CompensationDefinition.OperationId);
        Assert.Equal(4, item.CompensationRecord.Version);
        Assert.Contains(("crm", "restore_customer", 4), repository.Lookups);
    }

    [Fact]
    public async Task ResolveAsync_RejectsDirectParentRecursionBeforeRepositoryLookup()
    {
        var repository = new FakeDefinitionRepository();
        var resolver = new OperationSequenceDefinitionResolver(repository);

        await Assert.ThrowsAsync<OperationSequenceDefinitionException>(() =>
            resolver.ResolveAsync(
                "crm",
                ApplicationId,
                ParentDefinition(),
                Binding(Step("recursive", "submit_order", 7))));

        Assert.Empty(repository.Lookups);
    }

    [Fact]
    public async Task ResolveAsync_AllowsTwoStepsToPinTheSameOperationVersion()
    {
        var repository = new FakeDefinitionRepository();
        repository.Add(CreateRecord("archive_customer", 2));
        var resolver = new OperationSequenceDefinitionResolver(repository);

        var resolved = await resolver.ResolveAsync(
            "crm",
            ApplicationId,
            ParentDefinition(),
            Binding(
                Step("first", "archive_customer", 2),
                Step("second", "archive_customer", 2)));

        Assert.Equal(2, resolved.Count);
        Assert.Equal(new[] { 0, 1 }, resolved.Select(x => x.Order));
        Assert.Equal(2, repository.Lookups.Count);
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static OperationDefinition ParentDefinition(
        string outputType = "boolean",
        JsonNode? inputSchemaOverride = null,
        JsonNode? outputSchemaOverride = null)
    {
        using var input = JsonDocument.Parse((inputSchemaOverride ?? JsonNode.Parse("""{"type":"object","properties":{"customer_id":{"type":"string"}},"required":["customer_id"],"additionalProperties":false}"""))!.ToJsonString());
        var outputSchema = outputSchemaOverride ?? new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["archived"] = new JsonObject { ["type"] = outputType }
            },
            ["additionalProperties"] = false
        };
        using var output = JsonDocument.Parse(outputSchema.ToJsonString());
        return new OperationDefinition
        {
            OperationId = "submit_order",
            Version = 7,
            OperationKind = OperationContractConstants.OperationKindBusinessAction,
            Target = new OperationTarget { EntityId = "customer" },
            InputSchema = input.RootElement.Clone(),
            OutputSchema = output.RootElement.Clone()
        };
    }

    private static OperationBusinessActionBinding Binding(params OperationBusinessActionStep[] steps) =>
        new() { Type = "operation_sequence", Steps = steps };

    private static OperationBusinessActionStep Step(string stepId, string operationId, int version) =>
        new() { StepId = stepId, OperationId = operationId, Version = version };

    private static OperationDefinitionRecord CreateRecord(string operationId, int version, Guid? applicationId = null, string inputType = "string", bool requireCustomerId = false, bool useArrayInput = false, string concurrencyMode = "none", JsonNode? inputSchemaOverride = null, string operationKind = "update", bool requireArchivedOutput = true, string targetEntityId = "customer")
    {
        var node = JsonNode.Parse(SchemaTestHelper.ReadRepoText(
            "definitions/schemas/operation/samples/valid-archive-customer.json"))!.AsObject();
        node["operation_id"] = operationId;
        node["version"] = version;
        node["operation_kind"] = operationKind;
        node["target"]!["entity_id"] = targetEntityId;
        if (string.Equals(operationKind, "delete", StringComparison.Ordinal))
            node["effects"] = new JsonArray();
        var inputSchema = useArrayInput
            ? JsonNode.Parse("""{"type":"object","properties":{"items":{"type":"array","items":{"type":"object","properties":{"id":{"type":"string"}},"additionalProperties":false}}},"additionalProperties":false}""")!.AsObject()
            : new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["customer_id"] = new JsonObject { ["type"] = inputType }
                },
                ["additionalProperties"] = false
            };
        if (requireCustomerId)
            inputSchema["required"] = new JsonArray { JsonValue.Create("customer_id") };
        node["input_schema"] = inputSchemaOverride ?? inputSchema;
        node["output_schema"] = JsonNode.Parse(operationKind == "create"
            ? """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"],"additionalProperties":false}"""
            : requireArchivedOutput
                ? """{"type":"object","properties":{"archived":{"type":"boolean"}},"required":["archived"],"additionalProperties":false}"""
                : """{"type":"object","properties":{"archived":{"type":"boolean"}},"additionalProperties":false}""");
        node["concurrency_policy"] = concurrencyMode == "none"
            ? new JsonObject { ["mode"] = "none" }
            : new JsonObject { ["mode"] = concurrencyMode, ["field_id"] = "version" };
        var document = JsonSerializer.Deserialize<OperationDefinitionDocument>(node.ToJsonString())!;
        return new OperationDefinitionRecord
        {
            Id = Guid.NewGuid(),
            DefinitionId = Guid.NewGuid(),
            ApplicationDbId = applicationId ?? ApplicationId,
            OperationId = operationId,
            Version = version,
            Status = OperationContractConstants.LifecyclePublished,
            Document = document
        };
    }

    private sealed class FakeDefinitionRepository : IOperationDefinitionRepository
    {
        private readonly Dictionary<(string OperationId, int Version), OperationDefinitionRecord> _records = [];

        public List<(string ApplicationCode, string OperationId, int? Version)> Lookups { get; } = [];

        public void Add(OperationDefinitionRecord record) =>
            _records[(record.OperationId, record.Version)] = record;

        public Task<OperationDefinitionRecord?> GetPublishedAsync(
            string applicationCode,
            string operationId,
            int? version,
            CancellationToken cancellationToken = default)
        {
            Lookups.Add((applicationCode, operationId, version));
            var result = version is { } pinned
                && _records.TryGetValue((operationId, pinned), out var record)
                    ? record
                    : null;
            return Task.FromResult(result);
        }

        public Task<OperationDefinitionRecord?> GetCurrentAsync(
            string applicationCode,
            string operationId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<OperationDefinitionRecord?>(null);

        public Task<OperationDefinitionRecord> RegisterDraftAsync(
            string applicationCode,
            OperationDefinitionDocument document,
            Guid? createdBy,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<OperationDefinitionRecord> PublishAsync(
            string applicationCode,
            string operationId,
            Guid? operatorId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
