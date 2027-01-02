using System.Text.Json;
using System.Text.Json.Nodes;
using LowCodePlatform.Authorization.Application.Abstractions;
using LowCodePlatform.Authorization.Contracts;

namespace LowCodePlatform.Authorization.Application.Services;

/// <summary>
/// Default A3 field access evaluator. Pure and fail-closed; masking delegates to
/// <see cref="IFieldMasker"/> so no second masking implementation is introduced.
/// </summary>
public sealed class DefaultFieldAccessEvaluator : IFieldAccessEvaluator
{
    private readonly IFieldMasker _fieldMasker;

    public DefaultFieldAccessEvaluator(IFieldMasker fieldMasker)
    {
        _fieldMasker = fieldMasker ?? throw new ArgumentNullException(nameof(fieldMasker));
    }

    public bool IsFieldAllowed(
        IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies,
        string field,
        FieldAccessPurpose purpose)
    {
        if (string.IsNullOrWhiteSpace(field))
        {
            return false;
        }

        if (fieldPolicies is null
            || !fieldPolicies.TryGetValue(field, out var rule)
            || rule is null)
        {
            // No explicit rule: legacy policies remain permissive.
            return true;
        }

        if (!Enum.IsDefined(rule.Level))
        {
            return false;
        }

        var baseAllowed = rule.Level switch
        {
            FieldPermissionLevel.Hidden => false,
            FieldPermissionLevel.WriteOnly => purpose == FieldAccessPurpose.Write,
            FieldPermissionLevel.Masked => purpose is FieldAccessPurpose.Read
                or FieldAccessPurpose.Filter
                or FieldAccessPurpose.Sort
                or FieldAccessPurpose.Aggregate
                or FieldAccessPurpose.Export,
            FieldPermissionLevel.Read => purpose is FieldAccessPurpose.Read
                or FieldAccessPurpose.Compute
                or FieldAccessPurpose.Filter
                or FieldAccessPurpose.Sort
                or FieldAccessPurpose.Aggregate
                or FieldAccessPurpose.Export,
            FieldPermissionLevel.Edit => true,
            _ => false
        };
        if (!baseAllowed)
        {
            return false;
        }

        if (rule.Usages is null)
        {
            return true;
        }

        var requiredUsage = purpose switch
        {
            FieldAccessPurpose.Read => AuthorizationContractConstants.FieldUsageRead,
            FieldAccessPurpose.Write => AuthorizationContractConstants.FieldUsageWrite,
            FieldAccessPurpose.Filter => AuthorizationContractConstants.FieldUsageFilter,
            FieldAccessPurpose.Sort => AuthorizationContractConstants.FieldUsageSort,
            FieldAccessPurpose.Aggregate => AuthorizationContractConstants.FieldUsageAggregate,
            FieldAccessPurpose.Export => AuthorizationContractConstants.FieldUsageExport,
            FieldAccessPurpose.Compute => AuthorizationContractConstants.FieldUsageCompute,
            _ => string.Empty
        };
        return requiredUsage.Length > 0
            && rule.Usages.Contains(requiredUsage, StringComparer.Ordinal);
    }

    public FieldAccessDecision Evaluate(
        IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies,
        IReadOnlyCollection<string> fields,
        FieldAccessPurpose purpose)
    {
        var allowed = new List<string>();
        var denied = new List<string>();
        if (fields is null || fields.Count == 0)
        {
            return new FieldAccessDecision(allowed, denied);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var name = field ?? string.Empty;
            if (!seen.Add(name))
            {
                continue;
            }

            if (IsFieldAllowed(fieldPolicies, name, purpose))
            {
                allowed.Add(name);
            }
            else
            {
                denied.Add(name);
            }
        }

        return new FieldAccessDecision(allowed, denied);
    }

    public JsonElement ProjectReadableData(
        IReadOnlyDictionary<string, FieldPolicyRule>? fieldPolicies,
        JsonElement data)
    {
        var projected = new JsonObject();
        if (data.ValueKind != JsonValueKind.Object)
        {
            return ToElement(projected);
        }

        foreach (var property in data.EnumerateObject())
        {
            if (!IsFieldAllowed(fieldPolicies, property.Name, FieldAccessPurpose.Read))
            {
                continue;
            }

            FieldPolicyRule? rule = null;
            fieldPolicies?.TryGetValue(property.Name, out rule);

            if (rule?.Level == FieldPermissionLevel.Masked)
            {
                projected[property.Name] = property.Value.ValueKind == JsonValueKind.Null
                    ? null
                    : JsonValue.Create(MaskValue(property.Value, rule.MaskStrategy));
                continue;
            }

            projected[property.Name] = JsonNode.Parse(property.Value.GetRawText());
        }

        return ToElement(projected);
    }

    private string MaskValue(JsonElement value, string? maskStrategy)
    {
        var raw = value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : value.GetRawText();
        return _fieldMasker.Mask(raw, maskStrategy);
    }

    private static JsonElement ToElement(JsonObject node)
    {
        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }
}
