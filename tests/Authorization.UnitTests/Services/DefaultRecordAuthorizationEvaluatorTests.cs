using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class DefaultRecordAuthorizationEvaluatorTests
{
    private static readonly Guid PrincipalId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherPrincipalId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid DepartmentA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid DepartmentB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid ManagedDepartment = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
    private static readonly Guid RecordId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

    private readonly DefaultRecordAuthorizationEvaluator _evaluator = new();

    // ---------- U-01: record scope evaluation ----------

    [Fact]
    public void U01_AllScope_AllowsAnyRecord()
    {
        var result = Evaluate(RecordScopeAst.All(), Resource());

        Assert.True(result.Allowed);
        Assert.Null(result.DenyCode);
        Assert.Empty(result.DeniedFields);
    }

    [Fact]
    public void U01_NoneScope_Denies()
    {
        var result = Evaluate(RecordScopeAst.None(), Resource());

        Assert.False(result.Allowed);
        Assert.Equal(DefaultRecordAuthorizationEvaluator.ScopeForbiddenCode, result.DenyCode);
        Assert.Equal("OPERATION_FORBIDDEN", result.DenyCode);
    }

    [Fact]
    public void U01_CreatedBySelf_AllowsOnlyWhenCreatorMatchesPrincipal()
    {
        var allowed = Evaluate(RecordScopeAst.CreatedBySelf(), Resource(createdBy: PrincipalId));
        var denied = Evaluate(RecordScopeAst.CreatedBySelf(), Resource(createdBy: OtherPrincipalId));

        Assert.True(allowed.Allowed);
        Assert.False(denied.Allowed);
        Assert.Equal("OPERATION_FORBIDDEN", denied.DenyCode);
    }

    [Fact]
    public void U01_OwnedBySelf_AllowsOnlyWhenOwnerUserMatchesPrincipal()
    {
        var allowed = Evaluate(RecordScopeAst.OwnedBySelf(), Resource(ownerUserId: PrincipalId));
        var otherOwner = Evaluate(RecordScopeAst.OwnedBySelf(), Resource(ownerUserId: OtherPrincipalId));
        var noOwner = Evaluate(RecordScopeAst.OwnedBySelf(), new RecordAuthorizationResource(RecordId, DepartmentA, null, PrincipalId));

        Assert.True(allowed.Allowed);
        Assert.False(otherOwner.Allowed);
        Assert.False(noOwner.Allowed);
    }

    [Fact]
    public void U01_CurrentDepartment_MatchesActiveDepartmentOnly()
    {
        var allowed = Evaluate(RecordScopeAst.CurrentDepartment(), Resource(ownerDepartmentId: DepartmentA));
        var otherDepartment = Evaluate(RecordScopeAst.CurrentDepartment(), Resource(ownerDepartmentId: DepartmentB));
        var noOwnerDepartment = Evaluate(RecordScopeAst.CurrentDepartment(), new RecordAuthorizationResource(RecordId, null, PrincipalId, PrincipalId));

        Assert.True(allowed.Allowed);
        Assert.False(otherDepartment.Allowed);
        Assert.False(noOwnerDepartment.Allowed);
        Assert.Equal("OPERATION_FORBIDDEN", otherDepartment.DenyCode);
    }

    [Fact]
    public void U01_CurrentDepartment_WithoutActiveDepartment_Denies()
    {
        var principal = PrincipalWithoutDepartment();
        var context = new RecordAuthorizationContext(
            principal,
            Permit(RecordScopeAst.CurrentDepartment()),
            Resource(ownerDepartmentId: DepartmentA));

        var result = _evaluator.Evaluate(context);

        Assert.False(result.Allowed);
        Assert.Equal("OPERATION_FORBIDDEN", result.DenyCode);
    }

    [Fact]
    public void U01_SpecificDepartments_AllowsListedDepartmentOnly()
    {
        var scope = RecordScopeAst.SpecificDepartments([DepartmentA, DepartmentB]);
        var allowed = Evaluate(scope, Resource(ownerDepartmentId: DepartmentB));
        var denied = Evaluate(scope, Resource(ownerDepartmentId: ManagedDepartment));
        var noOwner = Evaluate(scope, new RecordAuthorizationResource(RecordId, null, PrincipalId, PrincipalId));

        Assert.True(allowed.Allowed);
        Assert.False(denied.Allowed);
        Assert.False(noOwner.Allowed);
    }

    [Fact]
    public void U01_SpecificDepartments_EmptyList_Denies()
    {
        var result = Evaluate(RecordScopeAst.SpecificDepartments([]), Resource(ownerDepartmentId: DepartmentA));

        Assert.False(result.Allowed);
        Assert.Equal("OPERATION_FORBIDDEN", result.DenyCode);
    }

    [Fact]
    public void U01_ManagedDepartments_AllowsManagedDepartmentOnly()
    {
        var scope = RecordScopeAst.ManagedDepartments();
        var allowed = Evaluate(scope, Resource(ownerDepartmentId: ManagedDepartment));
        var denied = Evaluate(scope, Resource(ownerDepartmentId: DepartmentB));

        Assert.True(allowed.Allowed);
        Assert.False(denied.Allowed);
    }

    [Fact]
    public void U01_ManagedDepartments_WithoutManagedDepartments_Denies()
    {
        var principal = Principal(managedDepartmentIds: []);
        var context = new RecordAuthorizationContext(
            principal,
            Permit(RecordScopeAst.ManagedDepartments()),
            Resource(ownerDepartmentId: ManagedDepartment));

        var result = _evaluator.Evaluate(context);

        Assert.False(result.Allowed);
        Assert.Equal("OPERATION_FORBIDDEN", result.DenyCode);
    }

    [Fact]
    public void U01_Union_AllowsWhenAnyChildMatches_AndDeniesWhenNoneMatch()
    {
        var scope = RecordScopeAst.Union([RecordScopeAst.CreatedBySelf(), RecordScopeAst.CurrentDepartment()]);
        var allowedByDepartment = Evaluate(scope, Resource(ownerDepartmentId: DepartmentA, createdBy: OtherPrincipalId));
        var denied = Evaluate(scope, Resource(ownerDepartmentId: DepartmentB, createdBy: OtherPrincipalId));

        Assert.True(allowedByDepartment.Allowed);
        Assert.False(denied.Allowed);
        Assert.Equal("OPERATION_FORBIDDEN", denied.DenyCode);
    }

    [Fact]
    public void U01_Union_EmptyOrNullChildren_Denies()
    {
        var empty = Evaluate(RecordScopeAst.Union([]), Resource());
        var nullChildren = Evaluate(new RecordScopeAst(RecordScopeAst.KindUnion, Children: null), Resource());

        Assert.False(empty.Allowed);
        Assert.False(nullChildren.Allowed);
    }

    [Fact]
    public void U01_Intersection_AllowsOnlyWhenAllChildrenMatch()
    {
        var scope = RecordScopeAst.Intersection([RecordScopeAst.OwnedBySelf(), RecordScopeAst.CurrentDepartment()]);
        var allowed = Evaluate(
            scope,
            Resource(ownerUserId: PrincipalId, ownerDepartmentId: DepartmentA));
        var wrongDepartment = Evaluate(
            scope,
            Resource(ownerUserId: PrincipalId, ownerDepartmentId: DepartmentB));
        var wrongOwner = Evaluate(
            scope,
            Resource(ownerUserId: OtherPrincipalId, ownerDepartmentId: DepartmentA));

        Assert.True(allowed.Allowed);
        Assert.False(wrongDepartment.Allowed);
        Assert.False(wrongOwner.Allowed);
    }

    [Fact]
    public void U01_Intersection_EmptyOrNullChildren_Denies()
    {
        var empty = Evaluate(RecordScopeAst.Intersection([]), Resource());
        var nullChildren = Evaluate(new RecordScopeAst(RecordScopeAst.KindIntersection, Children: null), Resource());

        Assert.False(empty.Allowed);
        Assert.False(nullChildren.Allowed);
    }

    [Fact]
    public void U01_NestedUnionAndIntersection_EvaluatesRecursively()
    {
        // (created_by_self OR owned_by_self) AND current_department
        var scope = RecordScopeAst.Intersection(
        [
            RecordScopeAst.Union([RecordScopeAst.CreatedBySelf(), RecordScopeAst.OwnedBySelf()]),
            RecordScopeAst.CurrentDepartment()
        ]);

        var allowed = Evaluate(
            scope,
            Resource(createdBy: PrincipalId, ownerUserId: OtherPrincipalId, ownerDepartmentId: DepartmentA));
        var allowedByOwner = Evaluate(
            scope,
            Resource(createdBy: OtherPrincipalId, ownerUserId: PrincipalId, ownerDepartmentId: DepartmentA));
        var deniedDepartment = Evaluate(
            scope,
            Resource(createdBy: PrincipalId, ownerUserId: PrincipalId, ownerDepartmentId: DepartmentB));
        var deniedBoth = Evaluate(
            scope,
            Resource(createdBy: OtherPrincipalId, ownerUserId: OtherPrincipalId, ownerDepartmentId: DepartmentA));

        Assert.True(allowed.Allowed);
        Assert.True(allowedByOwner.Allowed);
        Assert.False(deniedDepartment.Allowed);
        Assert.False(deniedBoth.Allowed);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("department")]
    public void U01_UnknownKind_Denies(string kind)
    {
        var result = Evaluate(new RecordScopeAst(kind), Resource());

        Assert.False(result.Allowed);
        Assert.Equal("OPERATION_FORBIDDEN", result.DenyCode);
    }

    [Fact]
    public void U01_NullScope_Denies()
    {
        var decision = new AuthorizationDecision(
            AuthorizationDecisionType.Permit,
            RecordScope: null!,
            FieldPolicies: new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            ReasonCodes: [AuthorizationContractConstants.EffectPermit],
            MatchedPolicyIds: []);
        var context = new RecordAuthorizationContext(Principal(), decision, Resource());

        var result = _evaluator.Evaluate(context);

        Assert.False(result.Allowed);
        Assert.Equal("OPERATION_FORBIDDEN", result.DenyCode);
    }

    [Fact]
    public void U01_NullChildInsideComposite_DeniesThatBranch()
    {
        var union = RecordScopeAst.Union([null!, RecordScopeAst.None()]);
        var intersection = RecordScopeAst.Intersection([null!, RecordScopeAst.All()]);

        Assert.False(Evaluate(union, Resource()).Allowed);
        Assert.False(Evaluate(intersection, Resource()).Allowed);
    }

    [Theory]
    [InlineData(AuthorizationDecisionType.Deny)]
    [InlineData(AuthorizationDecisionType.NotApplicable)]
    [InlineData(AuthorizationDecisionType.Indeterminate)]
    public void U01_NonPermitDecision_Denies(AuthorizationDecisionType decisionType)
    {
        var decision = new AuthorizationDecision(
            decisionType,
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            ReasonCodes: ["denied"],
            MatchedPolicyIds: []);
        var context = new RecordAuthorizationContext(Principal(), decision, Resource());

        var result = _evaluator.Evaluate(context);

        Assert.False(result.Allowed);
        Assert.Equal("OPERATION_FORBIDDEN", result.DenyCode);
    }

    // ---------- U-02: field write-policy matrix ----------

    [Fact]
    public void U02_FieldWithoutRule_IsWritable()
    {
        var result = EvaluateFields(
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            ["amount"]);

        Assert.True(result.Allowed);
        Assert.Empty(result.DeniedFields);
    }

    [Fact]
    public void U02_NullFieldsToWrite_IsAllowed()
    {
        var result = EvaluateFields(RecordScopeAst.All(), new Dictionary<string, FieldPolicyRule>(), null);

        Assert.True(result.Allowed);
        Assert.Empty(result.DeniedFields);
    }

    [Theory]
    [InlineData(FieldPermissionLevel.Edit)]
    [InlineData(FieldPermissionLevel.WriteOnly)]
    public void U02_WritableLevels_Allow(FieldPermissionLevel level)
    {
        var result = EvaluateFields(
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new FieldPolicyRule(level)
            },
            ["amount"]);

        Assert.True(result.Allowed);
        Assert.Null(result.DenyCode);
        Assert.Empty(result.DeniedFields);
    }

    [Theory]
    [InlineData(FieldPermissionLevel.Read)]
    [InlineData(FieldPermissionLevel.Masked)]
    [InlineData(FieldPermissionLevel.Hidden)]
    public void U02_NonWritableLevels_DenyWithFieldForbidden(FieldPermissionLevel level)
    {
        var result = EvaluateFields(
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new FieldPolicyRule(level)
            },
            ["amount"]);

        Assert.False(result.Allowed);
        Assert.Equal("OPERATION_FIELD_FORBIDDEN", result.DenyCode);
        Assert.Equal(DefaultRecordAuthorizationEvaluator.FieldForbiddenCode, result.DenyCode);
        Assert.Equal(new[] { "amount" }, result.DeniedFields);
    }

    [Fact]
    public void U02_UnknownFieldLevel_Denies()
    {
        var result = EvaluateFields(
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new FieldPolicyRule((FieldPermissionLevel)999)
            },
            ["amount"]);

        Assert.False(result.Allowed);
        Assert.Equal("OPERATION_FIELD_FORBIDDEN", result.DenyCode);
        Assert.Equal(new[] { "amount" }, result.DeniedFields);
    }

    [Fact]
    public void U02_MixedFields_ReportsOnlyDeniedFields()
    {
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["allowed_edit"] = new FieldPolicyRule(FieldPermissionLevel.Edit),
            ["allowed_write_only"] = new FieldPolicyRule(FieldPermissionLevel.WriteOnly),
            ["read_only"] = new FieldPolicyRule(FieldPermissionLevel.Read),
            ["hidden_field"] = new FieldPolicyRule(FieldPermissionLevel.Hidden),
            ["masked_field"] = new FieldPolicyRule(FieldPermissionLevel.Masked)
        };

        var result = EvaluateFields(
            RecordScopeAst.All(),
            policies,
            ["allowed_edit", "allowed_write_only", "no_rule", "read_only", "hidden_field", "masked_field"]);

        Assert.False(result.Allowed);
        Assert.Equal("OPERATION_FIELD_FORBIDDEN", result.DenyCode);
        Assert.Equal(new[] { "read_only", "hidden_field", "masked_field" }, result.DeniedFields);
    }

    [Fact]
    public void U02_ScopeDenial_TakesPrecedenceOverFieldEvaluation()
    {
        var result = EvaluateFields(
            RecordScopeAst.None(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
            {
                ["amount"] = new FieldPolicyRule(FieldPermissionLevel.Hidden)
            },
            ["amount"]);

        Assert.False(result.Allowed);
        Assert.Equal("OPERATION_FORBIDDEN", result.DenyCode);
        Assert.Empty(result.DeniedFields);
    }

    [Theory]
    [InlineData(AuthorizationDecisionType.Deny)]
    [InlineData(AuthorizationDecisionType.NotApplicable)]
    [InlineData(AuthorizationDecisionType.Indeterminate)]
    public void U02_NonPermitDecision_DeniesEvenWithoutFieldRules(AuthorizationDecisionType decisionType)
    {
        var decision = new AuthorizationDecision(
            decisionType,
            RecordScopeAst.All(),
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            ReasonCodes: ["denied"],
            MatchedPolicyIds: []);
        var context = new RecordAuthorizationContext(Principal(), decision, Resource(), ["amount"]);

        var result = _evaluator.Evaluate(context);

        Assert.False(result.Allowed);
        Assert.Equal("OPERATION_FORBIDDEN", result.DenyCode);
    }

    [Fact]
    public void U02_NullContext_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => _evaluator.Evaluate(null!));
    }

    private RecordAuthorizationResult Evaluate(RecordScopeAst scope, RecordAuthorizationResource resource) =>
        _evaluator.Evaluate(new RecordAuthorizationContext(Principal(), Permit(scope), resource));

    private RecordAuthorizationResult EvaluateFields(
        RecordScopeAst scope,
        IReadOnlyDictionary<string, FieldPolicyRule> fieldPolicies,
        IReadOnlyCollection<string>? fieldsToWrite)
    {
        var decision = new AuthorizationDecision(
            AuthorizationDecisionType.Permit,
            scope,
            fieldPolicies,
            AllowAggregate: false,
            ReasonCodes: [AuthorizationContractConstants.EffectPermit],
            MatchedPolicyIds: []);
        return _evaluator.Evaluate(new RecordAuthorizationContext(Principal(), decision, Resource(), fieldsToWrite));
    }

    private static AuthorizationDecision Permit(RecordScopeAst scope) =>
        new(
            AuthorizationDecisionType.Permit,
            scope,
            new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal),
            AllowAggregate: false,
            ReasonCodes: [AuthorizationContractConstants.EffectPermit],
            MatchedPolicyIds: []);

    private static PrincipalContext Principal(
        IReadOnlyList<Guid>? managedDepartmentIds = null,
        IReadOnlyList<string>? roleCodes = null) =>
        new(
            PrincipalId,
            "test.principal",
            "Test Principal",
            DepartmentA,
            roleCodes ?? new List<string> { "sales_operator" },
            managedDepartmentIds ?? new List<Guid> { ManagedDepartment },
            IsActive: true,
            DepartmentMemberships: [new DepartmentMembership(DepartmentA, IsPrimary: true)]);

    private static PrincipalContext PrincipalWithoutDepartment() =>
        new(
            PrincipalId,
            "test.principal",
            "Test Principal",
            null,
            ["sales_operator"],
            [ManagedDepartment],
            IsActive: true,
            DepartmentMemberships: []);

    private static RecordAuthorizationResource Resource(
        Guid? ownerDepartmentId = null,
        Guid? ownerUserId = null,
        Guid createdBy = default) =>
        new(
            RecordId,
            ownerDepartmentId ?? DepartmentA,
            ownerUserId ?? PrincipalId,
            createdBy == default ? PrincipalId : createdBy);
}
