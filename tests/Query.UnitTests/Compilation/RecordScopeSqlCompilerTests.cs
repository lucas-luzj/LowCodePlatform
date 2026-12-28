using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Application.Compilation;
using LowCodePlatform.Query.Contracts;
using Xunit;

namespace LowCodePlatform.Query.UnitTests.Compilation;

public sealed class RecordScopeSqlCompilerTests
{
    private static readonly Guid PrincipalId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DepartmentId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ManagedDepartmentA = Guid.Parse("33333333-3333-3333-3333-333333333331");
    private static readonly Guid ManagedDepartmentB = Guid.Parse("33333333-3333-3333-3333-333333333332");

    private readonly RecordScopeSqlCompiler _compiler = new();

    private static PrincipalContext Principal(Guid? departmentId = null, params Guid[] managedDepartments) =>
        new(
            PrincipalId: PrincipalId,
            Username: "sales_a",
            DisplayName: "销售员A",
            ActiveDepartmentId: departmentId,
            RoleCodes: ["sales"],
            ManagedDepartmentIds: managedDepartments,
            IsActive: true);

    private SqlFragment Compile(RecordScopeAst scope, PrincipalContext principal, string alias = "r0", int startIndex = 0)
    {
        var index = startIndex;
        return _compiler.Compile(alias, scope, principal, ref index);
    }

    [Fact]
    public void Compile_All_EmitsTrueWithoutParameters()
    {
        var fragment = Compile(RecordScopeAst.All(), Principal(DepartmentId));

        Assert.Equal("TRUE", fragment.Sql);
        Assert.Empty(fragment.Parameters);
    }

    [Fact]
    public void Compile_None_EmitsFalseWithoutParameters()
    {
        var fragment = Compile(RecordScopeAst.None(), Principal(DepartmentId));

        Assert.Equal("FALSE", fragment.Sql);
        Assert.Empty(fragment.Parameters);
    }

    [Fact]
    public void Compile_CreatedBySelf_BindsPrincipalIdAsParameter()
    {
        var fragment = Compile(RecordScopeAst.CreatedBySelf(), Principal(DepartmentId));

        Assert.Equal("r0.created_by = @p0", fragment.Sql);
        var parameter = Assert.Single(fragment.Parameters);
        Assert.Equal("p0", parameter.Name);
        Assert.Equal(PrincipalId, parameter.Value);
        Assert.Equal("uuid", parameter.DbTypeHint);
        Assert.DoesNotContain(PrincipalId.ToString("D"), fragment.Sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Compile_OwnedBySelf_BindsPrincipalIdAsParameter()
    {
        var fragment = Compile(RecordScopeAst.OwnedBySelf(), Principal(DepartmentId), alias: "r2", startIndex: 4);

        Assert.Equal("r2.owner_user_id = @p4", fragment.Sql);
        var parameter = Assert.Single(fragment.Parameters);
        Assert.Equal("p4", parameter.Name);
        Assert.Equal(PrincipalId, parameter.Value);
        Assert.Equal("uuid", parameter.DbTypeHint);
    }

    [Fact]
    public void Compile_CurrentDepartment_WithDepartment_BindsDepartmentId()
    {
        var fragment = Compile(RecordScopeAst.CurrentDepartment(), Principal(DepartmentId));

        Assert.Equal("r0.owner_department_id = @p0", fragment.Sql);
        var parameter = Assert.Single(fragment.Parameters);
        Assert.Equal(DepartmentId, parameter.Value);
        Assert.Equal("uuid", parameter.DbTypeHint);
        Assert.DoesNotContain(DepartmentId.ToString("D"), fragment.Sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Compile_CurrentDepartment_WithoutDepartment_FailsClosed()
    {
        var fragment = Compile(RecordScopeAst.CurrentDepartment(), Principal(departmentId: null));

        Assert.Equal("FALSE", fragment.Sql);
        Assert.Empty(fragment.Parameters);
    }

    [Fact]
    public void Compile_SpecificDepartments_EmptySet_FailsClosed()
    {
        var fragment = Compile(RecordScopeAst.SpecificDepartments([]), Principal(DepartmentId));

        Assert.Equal("FALSE", fragment.Sql);
        Assert.Empty(fragment.Parameters);
    }

    [Fact]
    public void Compile_SpecificDepartments_BindsUuidArrayParameter()
    {
        var fragment = Compile(
            RecordScopeAst.SpecificDepartments([ManagedDepartmentA, ManagedDepartmentB, ManagedDepartmentA]),
            Principal(DepartmentId));

        Assert.Equal("r0.owner_department_id = ANY(@p0)", fragment.Sql);
        var parameter = Assert.Single(fragment.Parameters);
        Assert.Equal(new[] { ManagedDepartmentA, ManagedDepartmentB }, Assert.IsType<Guid[]>(parameter.Value));
        Assert.Equal("uuid[]", parameter.DbTypeHint);
        Assert.DoesNotContain(ManagedDepartmentA.ToString("D"), fragment.Sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Compile_ManagedDepartments_EmptySet_FailsClosed()
    {
        var fragment = Compile(RecordScopeAst.ManagedDepartments(), Principal(DepartmentId));

        Assert.Equal("FALSE", fragment.Sql);
        Assert.Empty(fragment.Parameters);
    }

    [Fact]
    public void Compile_ManagedDepartments_BindsManagedDepartmentIds()
    {
        var fragment = Compile(RecordScopeAst.ManagedDepartments(), Principal(DepartmentId, ManagedDepartmentA, ManagedDepartmentB));

        Assert.Equal("r0.owner_department_id = ANY(@p0)", fragment.Sql);
        var parameter = Assert.Single(fragment.Parameters);
        Assert.Equal(new[] { ManagedDepartmentA, ManagedDepartmentB }, Assert.IsType<Guid[]>(parameter.Value));
        Assert.Equal("uuid[]", parameter.DbTypeHint);
    }

    [Fact]
    public void Compile_UnionAndIntersection_WrapsChildrenInParentheses()
    {
        var scope = RecordScopeAst.Union(
        [
            RecordScopeAst.OwnedBySelf(),
            RecordScopeAst.Intersection(
            [
                RecordScopeAst.CurrentDepartment(),
                RecordScopeAst.CreatedBySelf()
            ])
        ]);

        var fragment = Compile(scope, Principal(DepartmentId));

        Assert.Equal(
            "(r0.owner_user_id = @p0 OR (r0.owner_department_id = @p1 AND r0.created_by = @p2))",
            fragment.Sql);
        Assert.Equal(3, fragment.Parameters.Count);
        Assert.Equal("p0", fragment.Parameters[0].Name);
        Assert.Equal("p1", fragment.Parameters[1].Name);
        Assert.Equal("p2", fragment.Parameters[2].Name);
        Assert.Equal(PrincipalId, fragment.Parameters[0].Value);
        Assert.Equal(DepartmentId, fragment.Parameters[1].Value);
        Assert.Equal(PrincipalId, fragment.Parameters[2].Value);
    }

    [Fact]
    public void Compile_EmptyUnion_FailsClosed_AndEmptyIntersection_IsTrue()
    {
        Assert.Equal("FALSE", Compile(RecordScopeAst.Union([]), Principal(DepartmentId)).Sql);
        Assert.Equal("TRUE", Compile(RecordScopeAst.Intersection([]), Principal(DepartmentId)).Sql);
    }

    [Fact]
    public void Compile_NullScope_FailsClosed()
    {
        var index = 0;
        var fragment = _compiler.Compile("r0", null!, Principal(DepartmentId), ref index);

        Assert.Equal("FALSE", fragment.Sql);
        Assert.Empty(fragment.Parameters);
        Assert.Equal(0, index);
    }

    [Fact]
    public void Compile_InvalidTableAlias_IsRejected()
    {
        var index = 0;
        var exception = Assert.Throws<QueryException>(() =>
            _compiler.Compile("r0; DROP TABLE business.business_record", RecordScopeAst.All(), Principal(DepartmentId), ref index));

        Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, exception.Code);
        Assert.Equal(400, exception.HttpStatusCode);
    }

    [Fact]
    public void Compile_UnknownScopeKind_IsRejected()
    {
        var index = 0;
        var exception = Assert.Throws<QueryException>(() =>
            _compiler.Compile("r0", new RecordScopeAst("custom_sql"), Principal(DepartmentId), ref index));

        Assert.Equal(QueryErrorCodes.QuerySchemaInvalid, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public void Compile_AdvancesParameterIndexAcrossCalls()
    {
        var index = 0;
        var first = _compiler.Compile("r0", RecordScopeAst.OwnedBySelf(), Principal(DepartmentId), ref index);
        var second = _compiler.Compile("r1", RecordScopeAst.CurrentDepartment(), Principal(DepartmentId), ref index);

        Assert.Equal(2, index);
        Assert.Equal("r0.owner_user_id = @p0", first.Sql);
        Assert.Equal("r1.owner_department_id = @p1", second.Sql);
        Assert.Equal("p1", Assert.Single(second.Parameters).Name);
    }
}
