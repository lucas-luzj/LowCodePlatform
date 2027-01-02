using System.Text.Json;
using LowCodePlatform.BusinessData.Contracts;
using LowCodePlatform.Operation.Contracts;

namespace LowCodePlatform.Operation.Application.Services;

/// <summary>
/// Enforces the platform-wide maximum number of child rows affected by one full collection
/// replacement. Existing rows count because omitted rows may be deleted; explicit create items
/// count in addition to the existing collection.
/// </summary>
public static class OperationAggregateBatchBudget
{
    public static int AddRelationship(
        int currentAffectedCount,
        int existingChildCount,
        JsonElement desiredItems,
        string itemOperationField)
    {
        if (currentAffectedCount < 0 || existingChildCount < 0)
            throw new ArgumentOutOfRangeException(nameof(existingChildCount));
        if (desiredItems.ValueKind != JsonValueKind.Array)
            throw new OperationException(
                OperationErrorCodes.ChildCollectionInvalid,
                "A replacement child collection must be an array.",
                422);
        if (string.IsNullOrWhiteSpace(itemOperationField))
            throw new ArgumentException("Item operation field is required.", nameof(itemOperationField));

        var createCount = desiredItems.EnumerateArray().Count(item =>
            item.ValueKind == JsonValueKind.Object
            && item.TryGetProperty(itemOperationField, out var operation)
            && operation.ValueKind == JsonValueKind.String
            && string.Equals(operation.GetString(), "create", StringComparison.Ordinal));

        var affectedCount = checked(currentAffectedCount + existingChildCount + createCount);
        if (affectedCount > BusinessDataContractConstants.MaxChildrenPerRequest)
        {
            throw new OperationException(
                OperationErrorCodes.ChildCollectionInvalid,
                $"replace_child_collection exceeds the platform batch limit of {BusinessDataContractConstants.MaxChildrenPerRequest} affected child records.",
                422);
        }

        return affectedCount;
    }
}
