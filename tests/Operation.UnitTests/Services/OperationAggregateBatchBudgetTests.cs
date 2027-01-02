using System.Text.Json;
using LowCodePlatform.Operation.Application.Services;
using LowCodePlatform.Operation.Contracts;
using Xunit;

namespace LowCodePlatform.Operation.UnitTests.Services;

public sealed class OperationAggregateBatchBudgetTests
{
    [Fact]
    public void AddRelationship_AllowsExactlyThePlatformMaximum()
    {
        using var items = JsonDocument.Parse("""[{"mode":"create"}]""");

        var affected = OperationAggregateBatchBudget.AddRelationship(
            currentAffectedCount: 0,
            existingChildCount: 199,
            desiredItems: items.RootElement,
            itemOperationField: "mode");

        Assert.Equal(200, affected);
    }

    [Fact]
    public void AddRelationship_RejectsExistingRowsPlusCreatesAboveThePlatformMaximum()
    {
        using var items = JsonDocument.Parse("""[{"mode":"create"},{"mode":"create"}]""");

        var exception = Assert.Throws<OperationException>(() =>
            OperationAggregateBatchBudget.AddRelationship(
                currentAffectedCount: 0,
                existingChildCount: 199,
                desiredItems: items.RootElement,
                itemOperationField: "mode"));

        Assert.Equal(OperationErrorCodes.ChildCollectionInvalid, exception.Code);
        Assert.Equal(422, exception.HttpStatusCode);
    }

    [Fact]
    public void AddRelationship_AccumulatesAffectedRowsAcrossRelationships()
    {
        using var first = JsonDocument.Parse("""[{"mode":"update"}]""");
        using var second = JsonDocument.Parse("""[{"mode":"create"}]""");

        var used = OperationAggregateBatchBudget.AddRelationship(0, 100, first.RootElement, "mode");

        var exception = Assert.Throws<OperationException>(() =>
            OperationAggregateBatchBudget.AddRelationship(used, 100, second.RootElement, "mode"));

        Assert.Equal(OperationErrorCodes.ChildCollectionInvalid, exception.Code);
    }
}
