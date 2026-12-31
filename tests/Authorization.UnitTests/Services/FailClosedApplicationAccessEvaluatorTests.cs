using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class FailClosedApplicationAccessEvaluatorTests
{
    private static readonly PrincipalContext Principal = new(
        Guid.Parse("11111111-1111-4111-8111-111111111111"),
        "sales.user",
        "Sales User",
        ActiveDepartmentId: null,
        RoleCodes: ["sales_operator"],
        ManagedDepartmentIds: [],
        IsActive: true);

    [Fact]
    public async Task EvaluateAsync_AlwaysDenies_FailClosed()
    {
        var evaluator = new FailClosedApplicationAccessEvaluator();

        var decision = await evaluator.EvaluateAsync(
            Principal,
            Guid.Parse("22222222-2222-4222-8222-222222222222"),
            "sales_demo");

        Assert.False(decision.Allowed);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, decision.ReasonCode);
    }

    [Fact]
    public async Task EvaluateAsync_NullPrincipal_Throws()
    {
        var evaluator = new FailClosedApplicationAccessEvaluator();

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => evaluator.EvaluateAsync(null!, Guid.NewGuid(), "sales_demo"));
    }
}
