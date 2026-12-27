using LowCodePlatform.Definition.Application.Validation;
using LowCodePlatform.Definition.Contracts;
using Xunit;
using static LowCodePlatform.Definition.UnitTests.Validation.ValidationTestSupport;

namespace LowCodePlatform.Definition.UnitTests.Validation;

public sealed class RelationshipValidatorTests
{
    [Fact]
    public async Task MissingSourceEntity_ProducesRelationshipSourceEntityNotFound()
    {
        var relationship = Relationship(
            "customer_orders",
            "one_to_many",
            "ghost_customer",
            "sales_order",
            """{ "source_key": "id", "target_field_id": "customer_id" }""");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            ValidOrder(),
            relationship);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.RelationshipSourceEntityNotFound);
        Assert.Equal("ghost_customer", diagnostic.RelatedDefinitionId);
        Assert.Equal("content.source.entity_id", diagnostic.Path);
    }

    [Fact]
    public async Task MissingTargetEntity_ProducesRelationshipTargetEntityNotFound()
    {
        var relationship = Relationship(
            "customer_orders",
            "one_to_many",
            "customer",
            "ghost_order",
            """{ "source_key": "id", "target_field_id": "customer_id" }""");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            ValidCustomer(),
            relationship);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.RelationshipTargetEntityNotFound);
        Assert.Equal("ghost_order", diagnostic.RelatedDefinitionId);
        Assert.Equal("content.target.entity_id", diagnostic.Path);
    }

    [Fact]
    public async Task MissingMappingTargetField_ProducesRelationshipMappingFieldNotFound()
    {
        var relationship = Relationship(
            "customer_orders",
            "one_to_many",
            "customer",
            "sales_order",
            """{ "source_key": "id", "target_field_id": "missing_customer_id" }""");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            ValidCustomer(),
            ValidOrder(),
            relationship);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.RelationshipMappingFieldNotFound);
        Assert.Equal("content.mapping.target_field_id", diagnostic.Path);
        Assert.Equal("sales_order", diagnostic.RelatedDefinitionId);
    }

    [Fact]
    public async Task MappingReferenceFieldPointsToWrongEntity_ProducesRelationshipReferenceTargetMismatch()
    {
        var product = Entity("product", "Product", "[" + Field("product_code", "string") + "]");
        var order = Entity(
            "sales_order",
            "SalesOrder",
            "[" + ReferenceField("customer_id", "product") + "]");
        var relationship = Relationship(
            "customer_orders",
            "one_to_many",
            "customer",
            "sales_order",
            """{ "source_key": "id", "target_field_id": "customer_id" }""");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            ValidCustomer(),
            product,
            order,
            relationship);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.RelationshipReferenceTargetMismatch);
        Assert.Equal("content.mapping.target_field_id", diagnostic.Path);
        Assert.Equal("customer", diagnostic.RelatedDefinitionId);
    }

    [Fact]
    public async Task MappingDirectionDoesNotMatchCardinality_ProducesRelationshipCardinalityInvalid()
    {
        var relationship = Relationship(
            "customer_orders",
            "one_to_many",
            "customer",
            "sales_order",
            """{ "junction_entity_id": "customer_order_link", "source_field_id": "customer_id", "target_field_id": "order_id" }""");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            ValidCustomer(),
            ValidOrder(),
            relationship);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.RelationshipCardinalityInvalid);
        Assert.Equal("content.mapping", diagnostic.Path);
    }

    [Fact]
    public async Task UnknownRelationshipType_ProducesRelationshipCardinalityInvalid()
    {
        var relationship = Relationship(
            "customer_orders",
            "one_or_many",
            "customer",
            "sales_order",
            """{ "source_key": "id", "target_field_id": "customer_id" }""");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            ValidCustomer(),
            ValidOrder(),
            relationship);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.RelationshipCardinalityInvalid);
        Assert.Equal("content.relationship_type", diagnostic.Path);
    }

    [Fact]
    public async Task ManyToManyWithoutJunctionEntity_ProducesRelationshipJunctionEntityRequired()
    {
        var product = Entity("product", "Product", "[" + Field("product_code", "string") + "]");
        var category = Entity("category", "Category", "[" + Field("category_code", "string") + "]");
        var relationship = Relationship(
            "product_categories",
            "many_to_many",
            "product",
            "category",
            """{ "junction_entity_id": "product_category", "source_field_id": "product_id", "target_field_id": "category_id" }""");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            product,
            category,
            relationship);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.RelationshipJunctionEntityRequired);
        Assert.Equal("product_category", diagnostic.RelatedDefinitionId);
        Assert.Equal("content.mapping.junction_entity_id", diagnostic.Path);
    }

    [Fact]
    public async Task ManyToManyJunctionMissingReferenceField_ProducesRelationshipJunctionEntityRequired()
    {
        var product = Entity("product", "Product", "[" + Field("product_code", "string") + "]");
        var category = Entity("category", "Category", "[" + Field("category_code", "string") + "]");
        var junction = Entity(
            "product_category",
            "ProductCategory",
            "[" + ReferenceField("product_id", "product") + "]");
        var relationship = Relationship(
            "product_categories",
            "many_to_many",
            "product",
            "category",
            """{ "junction_entity_id": "product_category", "source_field_id": "product_id", "target_field_id": "category_id" }""");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            product,
            category,
            junction,
            relationship);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.RelationshipJunctionEntityRequired);
        Assert.Equal("content.mapping.target_field_id", diagnostic.Path);
        Assert.Equal("product_category", diagnostic.RelatedDefinitionId);
    }

    [Fact]
    public async Task ManyToManyWithValidJunctionEntity_ProducesNoDiagnostics()
    {
        var product = Entity("product", "Product", "[" + Field("product_code", "string") + "]");
        var category = Entity("category", "Category", "[" + Field("category_code", "string") + "]");
        var junction = Entity(
            "product_category",
            "ProductCategory",
            "[" + ReferenceField("product_id", "product") + ", " + ReferenceField("category_id", "category") + "]");
        var relationship = Relationship(
            "product_categories",
            "many_to_many",
            "product",
            "category",
            """{ "junction_entity_id": "product_category", "source_field_id": "product_id", "target_field_id": "category_id" }""");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            product,
            category,
            junction,
            relationship);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task UnknownDeletePolicy_ProducesRelationshipDeletePolicyInvalid()
    {
        var relationship = Relationship(
            "customer_orders",
            "one_to_many",
            "customer",
            "sales_order",
            """{ "source_key": "id", "target_field_id": "customer_id" }""",
            deletePolicy: "destroy");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            ValidCustomer(),
            ValidOrder(),
            relationship);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.RelationshipDeletePolicyInvalid);
        Assert.Equal("content.lifecycle.delete_policy", diagnostic.Path);
    }

    [Fact]
    public async Task AggregateChildWithSetNull_ProducesRelationshipDeletePolicyInvalid()
    {
        var relationship = Relationship(
            "order_items",
            "one_to_many",
            "sales_order",
            "customer",
            """{ "source_key": "id", "target_field_id": "customer_id" }""",
            ownership: "aggregate_child",
            deletePolicy: "set_null");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            ValidCustomer(),
            ValidOrder(),
            relationship);

        var diagnostic = SingleWithCode(diagnostics, DiagnosticCode.RelationshipDeletePolicyInvalid);
        Assert.Equal("content.lifecycle.delete_policy", diagnostic.Path);
    }

    [Fact]
    public async Task IndependentWithSetNull_ProducesNoDiagnostics()
    {
        var relationship = Relationship(
            "customer_orders",
            "one_to_many",
            "customer",
            "sales_order",
            """{ "source_key": "id", "target_field_id": "customer_id" }""",
            ownership: "independent",
            deletePolicy: "set_null");

        var diagnostics = await ValidateAsync(
            new RelationshipValidator(),
            ValidCustomer(),
            ValidOrder(),
            relationship);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task ValidPackage_ProducesNoDiagnostics()
    {
        var diagnostics = await ValidateAsync(new RelationshipValidator(), ValidPackage());

        Assert.Empty(diagnostics);
    }
}
