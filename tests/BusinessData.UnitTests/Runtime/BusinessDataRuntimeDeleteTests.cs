using System.Text.Json;
using LowCodePlatform.BusinessData.Application.Abstractions;
using LowCodePlatform.BusinessData.Contracts;
using Xunit;

namespace LowCodePlatform.BusinessData.UnitTests.Runtime;

public sealed class BusinessDataRuntimeDeleteTests
{
    private static readonly Guid ParentEntityId = Guid.Parse("41414141-4141-4141-4141-414141414141");
    private static readonly Guid ChildEntityId = Guid.Parse("42424242-4242-4242-4242-424242424242");
    private static readonly Guid GrandChildEntityId = Guid.Parse("43434343-4343-4343-4343-434343434343");
    private static readonly Guid ParentChildrenRelationshipId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid ChildGrandChildrenRelationshipId = Guid.Parse("45454545-4545-4545-4545-454545454545");

    [Fact]
    public async Task DeleteAsync_Restrict_WithActiveReference_Throws409AndKeepsRecord()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var order = await harness.Runtime.CreateAsync(RuntimeTestData.CreateCommand(
            RuntimeTestData.SalesOrderEntityCode,
            RuntimeTestData.SalesOrderJson(customer.Id)));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand(
                RuntimeTestData.CustomerEntityCode,
                customer.Id,
                expectedVersion: 1)));

        Assert.Equal(BusinessDataErrorCodes.RecordDeleteRestricted, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
        var storedCustomer = Assert.Single(harness.Records.All, record => record.Id == customer.Id);
        Assert.Null(storedCustomer.DeletedAt);
        Assert.Equal(1, storedCustomer.Version);
        var loaded = await harness.Runtime.GetAsync(RuntimeTestData.GetQuery(RuntimeTestData.CustomerEntityCode, customer.Id));
        Assert.Equal(1, loaded.Version);
        Assert.Equal(order.Id, Assert.Single(harness.Records.All, record => record.Id == order.Id).Id);
    }

    [Fact]
    public async Task DeleteAsync_Restrict_WithOnlySoftDeletedReferences_Succeeds()
    {
        var harness = CreateParentChildHarness("restrict", childReferenceRequired: false);
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId, ParentEntityId, parentId, """{ "name": "parent" }"""));
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            ChildEntityId,
            childId,
            $$"""{ "parent_id": "{{parentId:D}}", "name": "child" }""",
            deletedAt: harness.Time.GetUtcNow(),
            deletedBy: RuntimeTestData.PrincipalId));

        await harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand("parent", parentId, expectedVersion: 1));

        var parent = Assert.Single(harness.Records.All, record => record.Id == parentId);
        Assert.NotNull(parent.DeletedAt);
        Assert.Equal(2, parent.Version);
    }

    [Fact]
    public async Task DeleteAsync_NoReferences_SoftDeletesRecordAndAudits()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        var deletedAt = harness.Time.GetUtcNow();
        var actor = Guid.Parse("efefefef-0000-0000-0000-000000000001");
        var commitsBefore = harness.Transactions.CommitCount;

        await harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand(
            RuntimeTestData.CustomerEntityCode,
            customer.Id,
            expectedVersion: 1,
            context: RuntimeTestData.Context(principalId: actor)));

        var stored = Assert.Single(harness.Records.All);
        Assert.Equal(2, stored.Version);
        Assert.Equal(deletedAt, stored.DeletedAt);
        Assert.Equal(actor, stored.DeletedBy);
        Assert.Equal(actor, stored.ModifiedBy);
        Assert.Equal(deletedAt, stored.ModifiedAt);
        Assert.Equal(commitsBefore + 1, harness.Transactions.CommitCount);

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.GetAsync(RuntimeTestData.GetQuery(RuntimeTestData.CustomerEntityCode, customer.Id)));
        Assert.Equal(BusinessDataErrorCodes.RecordNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Fact]
    public async Task DeleteAsync_VersionMismatch_Throws409()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand(
                RuntimeTestData.CustomerEntityCode,
                customer.Id,
                expectedVersion: 2)));

        Assert.Equal(BusinessDataErrorCodes.RecordVersionConflict, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
        Assert.Null(Assert.Single(harness.Records.All).DeletedAt);
    }

    [Fact]
    public async Task DeleteAsync_UnknownRecord_Throws404()
    {
        var harness = RuntimeHarness.CreateSalesDemo();

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand(
                RuntimeTestData.CustomerEntityCode,
                Guid.NewGuid(),
                expectedVersion: 1)));

        Assert.Equal(BusinessDataErrorCodes.RecordNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    [Theory]
    [InlineData("cascade")]
    [InlineData("soft_delete")]
    public async Task DeleteAsync_CascadeOrSoftDelete_SoftDeletesChildrenInSameTransaction(string deletePolicy)
    {
        var harness = CreateParentChildHarness(deletePolicy, childReferenceRequired: false);
        var parentId = Guid.NewGuid();
        var firstChildId = Guid.NewGuid();
        var secondChildId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId, ParentEntityId, parentId, """{ "name": "parent" }"""));
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            ChildEntityId,
            firstChildId,
            $$"""{ "parent_id": "{{parentId:D}}", "name": "c1" }"""));
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            ChildEntityId,
            secondChildId,
            $$"""{ "parent_id": "{{parentId:D}}", "name": "c2" }"""));
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        var deletedAt = harness.Time.GetUtcNow();

        await harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand("parent", parentId, expectedVersion: 1));

        Assert.Equal(1, harness.Transactions.ExecuteCount);
        Assert.Equal(1, harness.Transactions.CommitCount);
        Assert.Empty(harness.Relations.All);
        foreach (var recordId in new[] { parentId, firstChildId, secondChildId })
        {
            var stored = Assert.Single(harness.Records.All, record => record.Id == recordId);
            Assert.Equal(2, stored.Version);
            Assert.Equal(deletedAt, stored.DeletedAt);
            Assert.Equal(RuntimeTestData.PrincipalId, stored.DeletedBy);
        }
    }

    [Fact]
    public async Task DeleteAsync_SetNull_ClearsNullableChildReferenceField()
    {
        var harness = CreateParentChildHarness("set_null", childReferenceRequired: false);
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId, ParentEntityId, parentId, """{ "name": "parent" }"""));
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            ChildEntityId,
            childId,
            $$"""{ "parent_id": "{{parentId:D}}", "name": "child" }"""));
        harness.Time.Advance(TimeSpan.FromMinutes(2));
        var now = harness.Time.GetUtcNow();
        var actor = Guid.Parse("fafafafa-0000-0000-0000-000000000001");

        await harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand(
            "parent",
            parentId,
            expectedVersion: 1,
            context: RuntimeTestData.Context(principalId: actor)));

        var parent = Assert.Single(harness.Records.All, record => record.Id == parentId);
        Assert.NotNull(parent.DeletedAt);
        Assert.Equal(2, parent.Version);

        var child = Assert.Single(harness.Records.All, record => record.Id == childId);
        Assert.Null(child.DeletedAt);
        Assert.Equal(2, child.Version);
        Assert.Equal(JsonValueKind.Null, child.Data.GetProperty("parent_id").ValueKind);
        Assert.Equal("child", child.Data.GetProperty("name").GetString());
        Assert.Equal(actor, child.ModifiedBy);
        Assert.Equal(now, child.ModifiedAt);
    }

    [Fact]
    public async Task DeleteAsync_SetNull_OnNonNullableField_Throws409AndRollsBack()
    {
        var harness = CreateParentChildHarness("set_null", childReferenceRequired: true);
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId, ParentEntityId, parentId, """{ "name": "parent" }"""));
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            ChildEntityId,
            childId,
            $$"""{ "parent_id": "{{parentId:D}}", "name": "child" }"""));

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand("parent", parentId, expectedVersion: 1)));

        Assert.Equal(BusinessDataErrorCodes.RecordDeleteRestricted, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
        Assert.Equal(1, harness.Transactions.RollbackCount);
        var parent = Assert.Single(harness.Records.All, record => record.Id == parentId);
        Assert.Null(parent.DeletedAt);
        Assert.Equal(1, parent.Version);
        var child = Assert.Single(harness.Records.All, record => record.Id == childId);
        Assert.Null(child.DeletedAt);
        Assert.Equal(1, child.Version);
        Assert.Equal(parentId.ToString("D"), child.Data.GetProperty("parent_id").GetString());
    }

    [Fact]
    public async Task DeleteAsync_SetNull_WithNoReferences_Succeeds()
    {
        var harness = CreateParentChildHarness("set_null", childReferenceRequired: true);
        var parentId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId, ParentEntityId, parentId, """{ "name": "parent" }"""));

        await harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand("parent", parentId, expectedVersion: 1));

        Assert.NotNull(Assert.Single(harness.Records.All).DeletedAt);
    }

    [Fact]
    public async Task DeleteAsync_Cascade_OnlyAffectsOneLevel()
    {
        var harness = CreateThreeLevelHarness("cascade");
        var parentId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        var grandChildId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId, ParentEntityId, parentId, """{ "name": "parent" }"""));
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            ChildEntityId,
            childId,
            $$"""{ "parent_id": "{{parentId:D}}", "name": "child" }"""));
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            GrandChildEntityId,
            grandChildId,
            $$"""{ "child_id": "{{childId:D}}", "name": "grandchild" }"""));

        await harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand("parent", parentId, expectedVersion: 1));

        Assert.NotNull(Assert.Single(harness.Records.All, record => record.Id == parentId).DeletedAt);
        Assert.NotNull(Assert.Single(harness.Records.All, record => record.Id == childId).DeletedAt);
        var grandChild = Assert.Single(harness.Records.All, record => record.Id == grandChildId);
        Assert.Null(grandChild.DeletedAt);
        Assert.Equal(1, grandChild.Version);
    }

    [Fact]
    public async Task DeleteAsync_ManyToManyRestrict_WithRelation_Throws409()
    {
        var harness = CreateManyToManyHarness("restrict");
        var (studentId, _) = await SeedAndLinkManyToManyAsync(harness);

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand("student", studentId, expectedVersion: 1)));

        Assert.Equal(BusinessDataErrorCodes.RecordDeleteRestricted, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
        Assert.Single(harness.Relations.All);
        Assert.Null(Assert.Single(harness.Records.All, record => record.Id == studentId).DeletedAt);
    }

    [Fact]
    public async Task DeleteAsync_ManyToManyCascade_RemovesRelationRows()
    {
        var harness = CreateManyToManyHarness("cascade");
        var (studentId, _) = await SeedAndLinkManyToManyAsync(harness);

        await harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand("student", studentId, expectedVersion: 1));

        Assert.Empty(harness.Relations.All);
        var student = Assert.Single(harness.Records.All, record => record.Id == studentId);
        Assert.NotNull(student.DeletedAt);
        Assert.Equal(2, student.Version);
    }

    [Fact]
    public async Task DeleteAsync_ManyToManySetNull_WithRelation_Throws409()
    {
        var harness = CreateManyToManyHarness("set_null");
        var (studentId, _) = await SeedAndLinkManyToManyAsync(harness);

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand("student", studentId, expectedVersion: 1)));

        Assert.Equal(BusinessDataErrorCodes.RecordDeleteRestricted, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
        Assert.Single(harness.Relations.All);
    }

    [Fact]
    public async Task DeleteAsync_ConcurrentVersionChangeBeforeSoftDelete_Throws409()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var stored = Assert.Single(harness.Records.All);
        harness.Records.BeforeSoftDelete = () => harness.Records.Put(stored with { Version = 2 });

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand(
                RuntimeTestData.CustomerEntityCode,
                customer.Id,
                expectedVersion: 1)));

        Assert.Equal(BusinessDataErrorCodes.RecordVersionConflict, exception.Code);
        Assert.Equal(409, exception.HttpStatusCode);
    }

    [Fact]
    public async Task DeleteAsync_RecordDeletedBeforeSoftDelete_Throws404()
    {
        var harness = RuntimeHarness.CreateSalesDemo();
        var customer = await harness.Runtime.CreateAsync(
            RuntimeTestData.CreateCommand(RuntimeTestData.CustomerEntityCode, RuntimeTestData.CustomerJson()));
        var stored = Assert.Single(harness.Records.All);
        harness.Records.BeforeSoftDelete = () => harness.Records.Put(stored with
        {
            Version = 2,
            DeletedAt = harness.Time.GetUtcNow(),
            DeletedBy = RuntimeTestData.PrincipalId
        });

        var exception = await Assert.ThrowsAsync<BusinessDataException>(() =>
            harness.Runtime.DeleteAsync(RuntimeTestData.DeleteCommand(
                RuntimeTestData.CustomerEntityCode,
                customer.Id,
                expectedVersion: 1)));

        Assert.Equal(BusinessDataErrorCodes.RecordNotFound, exception.Code);
        Assert.Equal(404, exception.HttpStatusCode);
    }

    private static RuntimeHarness CreateParentChildHarness(string deletePolicy, bool childReferenceRequired)
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, RuntimeTestData.ApplicationCode));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            ParentEntityId,
            "parent",
            """[{ "field_id": "name", "type": "string", "required": true }]"""));
        var childFields = childReferenceRequired
            ? """
              [
                {
                  "field_id": "parent_id",
                  "type": "reference",
                  "required": true,
                  "type_config": { "target_entity_id": "parent" }
                },
                { "field_id": "name", "type": "string", "required": false }
              ]
              """
            : """
              [
                {
                  "field_id": "parent_id",
                  "type": "reference",
                  "required": false,
                  "type_config": { "target_entity_id": "parent" }
                },
                { "field_id": "name", "type": "string", "required": false }
              ]
              """;
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            ChildEntityId,
            "child",
            childFields));
        harness.Definitions.Add(RuntimeTestData.RelationshipDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            ParentChildrenRelationshipId,
            "parent_children",
            "one_to_many",
            "parent",
            "child",
            targetFieldId: "parent_id",
            deletePolicy: deletePolicy));
        return harness;
    }

    private static RuntimeHarness CreateThreeLevelHarness(string deletePolicy)
    {
        var harness = CreateParentChildHarness(deletePolicy, childReferenceRequired: false);
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            GrandChildEntityId,
            "grandchild",
            """
            [
              {
                "field_id": "child_id",
                "type": "reference",
                "required": false,
                "type_config": { "target_entity_id": "child" }
              },
              { "field_id": "name", "type": "string", "required": false }
            ]
            """));
        harness.Definitions.Add(RuntimeTestData.RelationshipDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            ChildGrandChildrenRelationshipId,
            "child_grandchildren",
            "one_to_many",
            "child",
            "grandchild",
            targetFieldId: "child_id",
            deletePolicy: deletePolicy));
        return harness;
    }

    private static RuntimeHarness CreateManyToManyHarness(string deletePolicy)
    {
        var harness = new RuntimeHarness();
        harness.Applications.Add(RuntimeTestData.Application(RuntimeTestData.ApplicationDbId, RuntimeTestData.ApplicationCode));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            Guid.Parse("51515151-5151-5151-5151-515151515151"),
            "student",
            """[{ "field_id": "name", "type": "string", "required": true }]"""));
        harness.Definitions.Add(RuntimeTestData.EntityDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            Guid.Parse("52525252-5252-5252-5252-525252525252"),
            "course",
            """[{ "field_id": "title", "type": "string", "required": true }]"""));
        harness.Definitions.Add(RuntimeTestData.RelationshipDefinition(
            RuntimeTestData.ApplicationDbId,
            RuntimeTestData.ApplicationCode,
            Guid.Parse("53535353-5353-5353-5353-535353535353"),
            "student_courses",
            "many_to_many",
            "student",
            "course",
            deletePolicy: deletePolicy));
        return harness;
    }

    private static async Task<(Guid StudentId, Guid CourseId)> SeedAndLinkManyToManyAsync(RuntimeHarness harness)
    {
        var studentId = Guid.NewGuid();
        var courseId = Guid.NewGuid();
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            Guid.Parse("51515151-5151-5151-5151-515151515151"),
            studentId,
            """{ "name": "student" }"""));
        harness.Records.Put(RuntimeTestData.Record(
            RuntimeTestData.ApplicationDbId,
            Guid.Parse("52525252-5252-5252-5252-525252525252"),
            courseId,
            """{ "title": "course" }"""));
        await harness.Runtime.CreateRelationAsync(new CreateRelationCommand(
            RuntimeTestData.ApplicationCode,
            "student_courses",
            studentId,
            courseId,
            RuntimeTestData.Context()));
        return (studentId, courseId);
    }
}
