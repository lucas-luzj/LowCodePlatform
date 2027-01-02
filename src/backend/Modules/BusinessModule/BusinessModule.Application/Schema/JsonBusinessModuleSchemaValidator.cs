using System.Text.Json;
using Json.Schema;
using LowCodePlatform.BusinessModule.Contracts;

namespace LowCodePlatform.BusinessModule.Application.Schema;

/// <summary>
/// Offline validator for the frozen REM-BDM-001/002 module definition schema.
/// The schema is loaded from the repository artifact and contains only local fragment references.
/// </summary>
public sealed class JsonBusinessModuleSchemaValidator : IBusinessModuleSchemaValidator
{
    private readonly JsonSchema _schema;

    public JsonBusinessModuleSchemaValidator(string schemaPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaPath);
        var fullPath = Path.GetFullPath(schemaPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Business module schema file was not found.", fullPath);
        }

        _schema = JsonSchema.FromText(File.ReadAllText(fullPath));
    }

    public static JsonBusinessModuleSchemaValidator CreateDefault()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                var candidate = Path.Combine(
                    directory.FullName,
                    "definitions",
                    "schemas",
                    "remaining",
                    "business-module-definition.schema.json");
                if (File.Exists(candidate))
                    return new JsonBusinessModuleSchemaValidator(candidate);
                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException(
            "Could not locate definitions/schemas/remaining/business-module-definition.schema.json.");
    }

    public IReadOnlyList<BusinessModuleDiagnostic> Validate(JsonElement document)
    {
        if (document.ValueKind != JsonValueKind.Object)
        {
            return
            [
                new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.InvalidDefinition,
                    "Business module definition must be a JSON object.")
            ];
        }

        try
        {
            var results = _schema.Evaluate(document, new EvaluationOptions
            {
                OutputFormat = OutputFormat.Hierarchical,
                RequireFormatValidation = true,
                ValidateAgainstMetaSchema = false
            });

            return results.IsValid
                ? []
                : [new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.InvalidDefinition,
                    "Business module definition failed the frozen JSON Schema contract.")];
        }
        catch (Exception)
        {
            // Schema evaluation failures are deliberately non-diagnostic to callers; no raw
            // document fragments or resolver internals are returned.
            return
            [
                new BusinessModuleDiagnostic(
                    BusinessModuleContractConstants.InvalidDefinition,
                    "Business module definition could not be validated.")
            ];
        }
    }
}
