using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Domain;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.RecordScope;

public sealed class RecordScopeNormalizerTests
{
    private static readonly Guid DeptA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DeptB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void Normalize_Null_ThrowsPolicyInvalid()
    {
        var exception = Assert.Throws<AuthorizationException>(() => RecordScopeNormalizer.Normalize(null));

        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown")]
    [InlineData("department")]
    public void Normalize_UnknownOrEmptyKind_ThrowsPolicyInvalid(string kind)
    {
        var exception = Assert.Throws<AuthorizationException>(
            () => RecordScopeNormalizer.Normalize(new RecordScopeAst(kind)));

        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
    }

    [Theory]
    [InlineData("all")]
    [InlineData("none")]
    [InlineData("created_by_self")]
    [InlineData("owned_by_self")]
    [InlineData("current_department")]
    [InlineData("managed_departments")]
    public void Normalize_LeafKinds_ReturnsCanonicalNode(string kind)
    {
        var normalized = RecordScopeNormalizer.Normalize(new RecordScopeAst(kind));

        Assert.Equal(kind, normalized.Kind);
        Assert.Null(normalized.DepartmentIds);
        Assert.Null(normalized.Children);
    }

    [Fact]
    public void Normalize_KindWithWhitespaceAndUppercase_IsCanonicalized()
    {
        var normalized = RecordScopeNormalizer.Normalize(new RecordScopeAst("  ALL "));

        Assert.Equal(RecordScopeAst.KindAll, normalized.Kind);
    }

    [Fact]
    public void Normalize_UnionWithNullChildren_ThrowsPolicyInvalid()
    {
        var scope = new RecordScopeAst(RecordScopeAst.KindUnion);

        var exception = Assert.Throws<AuthorizationException>(() => RecordScopeNormalizer.Normalize(scope));

        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
    }

    [Fact]
    public void Normalize_UnionWithEmptyChildren_ThrowsPolicyInvalid()
    {
        var scope = new RecordScopeAst(RecordScopeAst.KindUnion, Children: []);

        var exception = Assert.Throws<AuthorizationException>(() => RecordScopeNormalizer.Normalize(scope));

        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
    }

    [Fact]
    public void Normalize_IntersectionWithEmptyChildren_ThrowsPolicyInvalid()
    {
        var scope = new RecordScopeAst(RecordScopeAst.KindIntersection, Children: []);

        var exception = Assert.Throws<AuthorizationException>(() => RecordScopeNormalizer.Normalize(scope));

        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
    }

    [Fact]
    public void Normalize_UnionWithNullChild_ThrowsPolicyInvalid()
    {
        var scope = RecordScopeAst.Union([RecordScopeAst.All(), null!]);

        var exception = Assert.Throws<AuthorizationException>(() => RecordScopeNormalizer.Normalize(scope));

        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
    }

    [Fact]
    public void Normalize_LeafWithChildren_ThrowsPolicyInvalid()
    {
        var scope = new RecordScopeAst(RecordScopeAst.KindAll, Children: [RecordScopeAst.None()]);

        var exception = Assert.Throws<AuthorizationException>(() => RecordScopeNormalizer.Normalize(scope));

        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
    }

    [Fact]
    public void Normalize_NonSpecificKindWithDepartmentIds_ThrowsPolicyInvalid()
    {
        var scope = new RecordScopeAst(RecordScopeAst.KindAll, DepartmentIds: [DeptA]);

        var exception = Assert.Throws<AuthorizationException>(() => RecordScopeNormalizer.Normalize(scope));

        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
    }

    [Fact]
    public void Normalize_SpecificDepartments_DeduplicatesPreservingOrder()
    {
        var normalized = RecordScopeNormalizer.Normalize(
            RecordScopeAst.SpecificDepartments([DeptB, DeptA, DeptB, DeptA]));

        Assert.Equal(RecordScopeAst.KindSpecificDepartments, normalized.Kind);
        Assert.Equal([DeptB, DeptA], normalized.DepartmentIds);
    }

    [Fact]
    public void Normalize_SpecificDepartmentsWithNullIds_ReturnsEmptyList()
    {
        var normalized = RecordScopeNormalizer.Normalize(new RecordScopeAst(RecordScopeAst.KindSpecificDepartments));

        Assert.Equal(RecordScopeAst.KindSpecificDepartments, normalized.Kind);
        Assert.NotNull(normalized.DepartmentIds);
        Assert.Empty(normalized.DepartmentIds!);
    }

    [Fact]
    public void Normalize_UnionContainingAll_SimplifiesToAll()
    {
        var normalized = RecordScopeNormalizer.Normalize(
            RecordScopeAst.Union([RecordScopeAst.ManagedDepartments(), RecordScopeAst.All()]));

        Assert.Equal(RecordScopeAst.KindAll, normalized.Kind);
    }

    [Fact]
    public void Normalize_UnionContainingNone_FiltersNone()
    {
        var normalized = RecordScopeNormalizer.Normalize(
            RecordScopeAst.Union([RecordScopeAst.None(), RecordScopeAst.OwnedBySelf()]));

        Assert.Equal(RecordScopeAst.KindOwnedBySelf, normalized.Kind);
    }

    [Fact]
    public void Normalize_UnionOfOnlyNone_SimplifiesToNone()
    {
        var normalized = RecordScopeNormalizer.Normalize(
            RecordScopeAst.Union([RecordScopeAst.None(), RecordScopeAst.None()]));

        Assert.Equal(RecordScopeAst.KindNone, normalized.Kind);
    }

    [Fact]
    public void Normalize_UnionFlattensNestedUnionsAndDeduplicatesChildren()
    {
        var scope = RecordScopeAst.Union(
        [
            RecordScopeAst.CreatedBySelf(),
            RecordScopeAst.Union([RecordScopeAst.OwnedBySelf(), RecordScopeAst.CreatedBySelf()])
        ]);

        var normalized = RecordScopeNormalizer.Normalize(scope);

        Assert.Equal(RecordScopeAst.KindUnion, normalized.Kind);
        Assert.NotNull(normalized.Children);
        Assert.Equal([RecordScopeAst.KindCreatedBySelf, RecordScopeAst.KindOwnedBySelf], normalized.Children!.Select(child => child.Kind));
    }

    [Fact]
    public void Normalize_IntersectionContainingNone_SimplifiesToNone()
    {
        var normalized = RecordScopeNormalizer.Normalize(
            RecordScopeAst.Intersection([RecordScopeAst.All(), RecordScopeAst.None()]));

        Assert.Equal(RecordScopeAst.KindNone, normalized.Kind);
    }

    [Fact]
    public void Normalize_IntersectionDropsAllAndUnwrapsSingleChild()
    {
        var normalized = RecordScopeNormalizer.Normalize(
            RecordScopeAst.Intersection([RecordScopeAst.All(), RecordScopeAst.CurrentDepartment()]));

        Assert.Equal(RecordScopeAst.KindCurrentDepartment, normalized.Kind);
    }

    [Fact]
    public void Normalize_IntersectionOfOnlyAll_SimplifiesToAll()
    {
        var normalized = RecordScopeNormalizer.Normalize(
            RecordScopeAst.Intersection([RecordScopeAst.All(), RecordScopeAst.All()]));

        Assert.Equal(RecordScopeAst.KindAll, normalized.Kind);
    }

    [Fact]
    public void Normalize_IntersectionKeepsMultipleChildren()
    {
        var normalized = RecordScopeNormalizer.Normalize(
            RecordScopeAst.Intersection(
            [
                RecordScopeAst.CurrentDepartment(),
                RecordScopeAst.SpecificDepartments([DeptA, DeptA])
            ]));

        Assert.Equal(RecordScopeAst.KindIntersection, normalized.Kind);
        Assert.NotNull(normalized.Children);
        Assert.Equal(2, normalized.Children!.Count);
        Assert.Equal([DeptA], normalized.Children[1].DepartmentIds);
    }

    [Fact]
    public void Normalize_NestedUnionWithUnknownKind_ThrowsPolicyInvalid()
    {
        var scope = RecordScopeAst.Union([RecordScopeAst.All(), new RecordScopeAst("bogus")]);

        var exception = Assert.Throws<AuthorizationException>(() => RecordScopeNormalizer.Normalize(scope));

        Assert.Equal(AuthorizationErrorCodes.PolicyInvalid, exception.Code);
    }

    [Fact]
    public void Union_MultiplePermitScopes_ContainsAllSimplifiesToAll()
    {
        var merged = RecordScopeNormalizer.Union(
        [
            RecordScopeAst.ManagedDepartments(),
            RecordScopeAst.All(),
            RecordScopeAst.SpecificDepartments([DeptA])
        ]);

        Assert.Equal(RecordScopeAst.KindAll, merged.Kind);
    }

    [Fact]
    public void Union_MultiplePermitScopes_CombinesWithoutAll()
    {
        var merged = RecordScopeNormalizer.Union(
        [
            RecordScopeAst.OwnedBySelf(),
            RecordScopeAst.SpecificDepartments([DeptB, DeptA, DeptB])
        ]);

        Assert.Equal(RecordScopeAst.KindUnion, merged.Kind);
        Assert.NotNull(merged.Children);
        Assert.Equal(2, merged.Children!.Count);
        Assert.Equal([DeptB, DeptA], merged.Children[1].DepartmentIds);
    }

    [Fact]
    public void Union_Empty_ReturnsNone()
    {
        Assert.Equal(RecordScopeAst.KindNone, RecordScopeNormalizer.Union([]).Kind);
    }

    [Fact]
    public void Intersection_Empty_ReturnsAll()
    {
        Assert.Equal(RecordScopeAst.KindAll, RecordScopeNormalizer.Intersection([]).Kind);
    }
}
