using LowCodePlatform.Authorization.Contracts;
using LowCodePlatform.Authorization.Domain;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class ResourceAuthorizationRegistryTests
{
    [Theory]
    [InlineData(AuthorizationContractConstants.ResourceTypeApplication, AuthorizationContractConstants.ActionDiscover)]
    [InlineData(AuthorizationContractConstants.ResourceTypeApplication, AuthorizationContractConstants.ActionAccess)]
    [InlineData(AuthorizationContractConstants.ResourceTypeApplication, AuthorizationContractConstants.ActionAdmin)]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionRead)]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionInteract)]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionDesign)]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionPublish)]
    [InlineData(AuthorizationContractConstants.ResourceTypeBusinessModule, AuthorizationContractConstants.ActionCreate)]
    [InlineData(AuthorizationContractConstants.ResourceTypeBusinessModule, AuthorizationContractConstants.ActionEditDraft)]
    [InlineData(AuthorizationContractConstants.ResourceTypeBusinessModule, AuthorizationContractConstants.ActionValidate)]
    [InlineData(AuthorizationContractConstants.ResourceTypeBusinessModule, AuthorizationContractConstants.ActionPublish)]
    [InlineData(AuthorizationContractConstants.ResourceTypeBusinessModule, AuthorizationContractConstants.ActionActivate)]
    [InlineData(AuthorizationContractConstants.ResourceTypeBusinessModule, AuthorizationContractConstants.ActionReadDraft)]
    [InlineData(AuthorizationContractConstants.ResourceTypeBusinessModule, AuthorizationContractConstants.ActionReadHistory)]
    [InlineData(AuthorizationContractConstants.ResourceTypeBusinessModule, AuthorizationContractConstants.ActionReadPublication)]
    public void IsValidAction_RegisteredPairs_ReturnsTrue(string resourceType, string action)
    {
        Assert.True(ResourceAuthorizationRegistry.IsValidResourceType(resourceType));
        Assert.True(ResourceAuthorizationRegistry.IsValidAction(resourceType, action));
    }

    [Theory]
    [InlineData("application", "read")]
    [InlineData("application", "publish")]
    [InlineData("page", "delete")]
    [InlineData("page", "admin")]
    [InlineData("entity", "read")]
    [InlineData("Application", "access")]
    [InlineData("application", "Access")]
    [InlineData("Page", "Read")]
    [InlineData("Application", "Read")]
    [InlineData("", "read")]
    [InlineData("   ", "read")]
    [InlineData("page", "")]
    [InlineData("page", "   ")]
    [InlineData(null, "read")]
    [InlineData("page", null)]
    public void IsValidAction_InvalidOrCaseMismatchedPairs_ReturnsFalse(string? resourceType, string? action)
    {
        Assert.False(ResourceAuthorizationRegistry.IsValidAction(resourceType, action));
    }

    [Theory]
    [InlineData("sales")]
    [InlineData("order_list")]
    [InlineData("OrderList-01")]
    [InlineData("role_sales_employee")]
    public void IsValidIdentifier_ValidValues_ReturnsTrue(string value)
    {
        Assert.True(ResourceAuthorizationRegistry.IsValidIdentifier(value));
    }

    [Fact]
    public void IsValidIdentifier_MaxLengthBoundary_Enforces150Chars()
    {
        Assert.True(ResourceAuthorizationRegistry.IsValidIdentifier(new string('a', 150)));
        Assert.False(ResourceAuthorizationRegistry.IsValidIdentifier(new string('a', 151)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("*")]
    [InlineData("sales*")]
    [InlineData("role_*")]
    [InlineData("*admin")]
    [InlineData(" sales")]
    [InlineData("sales ")]
    [InlineData(" sales ")]
    [InlineData("\tsales")]
    [InlineData("sales\n")]
    public void IsValidIdentifier_WildcardUntrimmedOrEmpty_ReturnsFalse(string? value)
    {
        Assert.False(ResourceAuthorizationRegistry.IsValidIdentifier(value));
    }

    [Fact]
    public void ValidateDepartmentScope_GlobalWithNull_IsValid()
    {
        var valid = ResourceAuthorizationRegistry.ValidateDepartmentScope(
            AuthorizationContractConstants.DepartmentScopeGlobal,
            departmentId: null,
            out var errorMessage);

        Assert.True(valid);
        Assert.Null(errorMessage);
    }

    [Fact]
    public void ValidateDepartmentScope_GlobalWithDepartmentId_IsInvalid()
    {
        var validWithId = ResourceAuthorizationRegistry.ValidateDepartmentScope(
            AuthorizationContractConstants.DepartmentScopeGlobal,
            Guid.NewGuid(),
            out var errorWithId);

        var validWithEmpty = ResourceAuthorizationRegistry.ValidateDepartmentScope(
            AuthorizationContractConstants.DepartmentScopeGlobal,
            Guid.Empty,
            out var errorWithEmpty);

        Assert.False(validWithId);
        Assert.NotNull(errorWithId);
        Assert.False(validWithEmpty);
        Assert.NotNull(errorWithEmpty);
    }

    [Fact]
    public void ValidateDepartmentScope_ExactDepartmentWithValidId_IsValid()
    {
        var valid = ResourceAuthorizationRegistry.ValidateDepartmentScope(
            AuthorizationContractConstants.DepartmentScopeExactDepartment,
            Guid.NewGuid(),
            out var errorMessage);

        Assert.True(valid);
        Assert.Null(errorMessage);
    }

    [Fact]
    public void ValidateDepartmentScope_ExactDepartmentWithNullOrEmptyId_IsInvalid()
    {
        var validNull = ResourceAuthorizationRegistry.ValidateDepartmentScope(
            AuthorizationContractConstants.DepartmentScopeExactDepartment,
            departmentId: null,
            out var errorNull);

        var validEmpty = ResourceAuthorizationRegistry.ValidateDepartmentScope(
            AuthorizationContractConstants.DepartmentScopeExactDepartment,
            Guid.Empty,
            out var errorEmpty);

        Assert.False(validNull);
        Assert.NotNull(errorNull);
        Assert.False(validEmpty);
        Assert.NotNull(errorEmpty);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("GLOBAL")]
    [InlineData("department")]
    [InlineData("current_department")]
    public void ValidateDepartmentScope_UnknownScope_IsInvalid(string? scope)
    {
        var valid = ResourceAuthorizationRegistry.ValidateDepartmentScope(
            scope,
            Guid.NewGuid(),
            out var errorMessage);

        Assert.False(valid);
        Assert.NotNull(errorMessage);
    }

    [Theory]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionDesign, true)]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionPublish, true)]
    [InlineData(AuthorizationContractConstants.ResourceTypeApplication, AuthorizationContractConstants.ActionAdmin, true)]
    [InlineData(AuthorizationContractConstants.ResourceTypeApplication, AuthorizationContractConstants.ActionDiscover, false)]
    [InlineData(AuthorizationContractConstants.ResourceTypeApplication, AuthorizationContractConstants.ActionAccess, false)]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionRead, false)]
    [InlineData(AuthorizationContractConstants.ResourceTypePage, AuthorizationContractConstants.ActionInteract, false)]
    [InlineData(AuthorizationContractConstants.ResourceTypeBusinessModule, AuthorizationContractConstants.ActionPublish, true)]
    [InlineData(AuthorizationContractConstants.ResourceTypeBusinessModule, AuthorizationContractConstants.ActionActivate, true)]
    [InlineData(AuthorizationContractConstants.ResourceTypeBusinessModule, AuthorizationContractConstants.ActionEditDraft, false)]
    [InlineData("Page", "design", false)]
    [InlineData("application", "Admin", false)]
    public void IsHighRiskAction_ReturnsExpectedFlag(string resourceType, string action, bool expected)
    {
        Assert.Equal(expected, ResourceAuthorizationRegistry.IsHighRiskAction(resourceType, action));
    }
}
