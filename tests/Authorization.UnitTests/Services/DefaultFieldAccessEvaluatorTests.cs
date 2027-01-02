using System.Text.Json;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Application.Services;
using LowCodePlatform.Authorization.Contracts;
using Xunit;

namespace LowCodePlatform.Authorization.UnitTests.Services;

public sealed class DefaultFieldAccessEvaluatorTests
{
    private readonly DefaultFieldAccessEvaluator _evaluator = new(new DefaultFieldMasker());

    private static IReadOnlyDictionary<string, FieldPolicyRule> Policies(
        string field,
        FieldPolicyRule rule) =>
        new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal) { [field] = rule };

    [Fact]
    public void NoRule_AllowsReadAndCompute()
    {
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal);

        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Read));
        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Compute));
    }

    [Theory]
    [InlineData(FieldPermissionLevel.Hidden)]
    [InlineData(FieldPermissionLevel.WriteOnly)]
    public void HiddenOrWriteOnly_DeniesReadAndCompute(FieldPermissionLevel level)
    {
        var policies = Policies("amount", new FieldPolicyRule(level));

        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Read));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Compute));
    }

    [Fact]
    public void Masked_AllowsReadButDeniesCompute()
    {
        var policies = Policies("amount", new FieldPolicyRule(FieldPermissionLevel.Masked, "full"));

        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Read));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Compute));
    }

    [Theory]
    [InlineData(FieldPermissionLevel.Read)]
    [InlineData(FieldPermissionLevel.Edit)]
    public void ReadOrEdit_AllowsReadAndComputeWithoutUsages(FieldPermissionLevel level)
    {
        var policies = Policies("amount", new FieldPolicyRule(level));

        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Read));
        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Compute));
    }

    [Fact]
    public void UsageWhitelist_ReadAndComputeAreIndependent()
    {
        var readOnly = Policies(
            "amount",
            new FieldPolicyRule(FieldPermissionLevel.Read, null, [AuthorizationContractConstants.FieldUsageRead]));
        var computeOnly = Policies(
            "amount",
            new FieldPolicyRule(FieldPermissionLevel.Read, null, [AuthorizationContractConstants.FieldUsageCompute]));

        Assert.True(_evaluator.IsFieldAllowed(readOnly, "amount", FieldAccessPurpose.Read));
        Assert.False(_evaluator.IsFieldAllowed(readOnly, "amount", FieldAccessPurpose.Compute));
        Assert.False(_evaluator.IsFieldAllowed(computeOnly, "amount", FieldAccessPurpose.Read));
        Assert.True(_evaluator.IsFieldAllowed(computeOnly, "amount", FieldAccessPurpose.Compute));
    }

    [Fact]
    public void WriteOnly_AllowsOnlyExplicitWritePurpose()
    {
        var policies = Policies(
            "amount",
            new FieldPolicyRule(
                FieldPermissionLevel.WriteOnly,
                null,
                [AuthorizationContractConstants.FieldUsageWrite]));

        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Write));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Read));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Compute));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Filter));
    }

    [Fact]
    public void UsageWhitelist_EnforcesFilterSortAggregateAndExportIndependently()
    {
        var policies = Policies(
            "amount",
            new FieldPolicyRule(
                FieldPermissionLevel.Read,
                null,
                [
                    AuthorizationContractConstants.FieldUsageFilter,
                    AuthorizationContractConstants.FieldUsageAggregate
                ]));

        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Filter));
        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Aggregate));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Read));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Sort));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Export));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Write));
    }

    [Fact]
    public void Masked_AllowsOnlyWhitelistedQueryUsagesButNeverWriteOrCompute()
    {
        var policies = Policies(
            "amount",
            new FieldPolicyRule(
                FieldPermissionLevel.Masked,
                "full",
                [
                    AuthorizationContractConstants.FieldUsageRead,
                    AuthorizationContractConstants.FieldUsageFilter,
                    AuthorizationContractConstants.FieldUsageSort,
                    AuthorizationContractConstants.FieldUsageAggregate,
                    AuthorizationContractConstants.FieldUsageExport
                ]));

        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Read));
        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Filter));
        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Sort));
        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Aggregate));
        Assert.True(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Export));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Write));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Compute));
    }

    [Fact]
    public void UndefinedLevel_FailsClosed()
    {
        var policies = Policies("amount", new FieldPolicyRule((FieldPermissionLevel)999));

        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Read));
        Assert.False(_evaluator.IsFieldAllowed(policies, "amount", FieldAccessPurpose.Compute));
    }

    [Fact]
    public void Evaluate_ReportsAllowedAndDeniedFieldNamesOnly()
    {
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["secret"] = new(FieldPermissionLevel.Hidden),
            ["masked"] = new(FieldPermissionLevel.Masked, "full"),
            ["readable"] = new(FieldPermissionLevel.Read)
        };

        var decision = _evaluator.Evaluate(
            policies,
            ["secret", "masked", "readable", "unlisted"],
            FieldAccessPurpose.Compute);

        Assert.False(decision.IsAllowed);
        Assert.Equal(["readable", "unlisted"], decision.AllowedFields);
        Assert.Equal(["secret", "masked"], decision.DeniedFields);
    }

    [Fact]
    public void ProjectReadableData_RemovesDeniedAndMasksMaskedFields()
    {
        var policies = new Dictionary<string, FieldPolicyRule>(StringComparer.Ordinal)
        {
            ["secret"] = new(FieldPermissionLevel.Hidden),
            ["write_only"] = new(FieldPermissionLevel.WriteOnly),
            ["masked"] = new(FieldPermissionLevel.Masked, "full"),
            ["read_only_usage"] = new(
                FieldPermissionLevel.Read,
                null,
                [AuthorizationContractConstants.FieldUsageCompute]),
            ["readable"] = new(FieldPermissionLevel.Read)
        };
        using var document = JsonDocument.Parse(
            """{"secret":"S","write_only":"W","masked":"MASK","read_only_usage":"R","readable":"OK","unlisted":1}""");

        var projected = _evaluator.ProjectReadableData(policies, document.RootElement);

        Assert.False(projected.TryGetProperty("secret", out _));
        Assert.False(projected.TryGetProperty("write_only", out _));
        Assert.False(projected.TryGetProperty("read_only_usage", out _));
        Assert.Equal("****", projected.GetProperty("masked").GetString());
        Assert.Equal("OK", projected.GetProperty("readable").GetString());
        Assert.Equal(1, projected.GetProperty("unlisted").GetInt32());
    }
}
