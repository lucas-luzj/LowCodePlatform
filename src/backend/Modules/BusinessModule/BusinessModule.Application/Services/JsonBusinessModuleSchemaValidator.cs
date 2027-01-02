using System.Text.Json;
using Json.Schema;
using LowCodePlatform.BusinessModule.Contracts;

namespace LowCodePlatform.BusinessModule.Application.Services;

/// <summary>
/// Offline validator for the frozen BusinessModuleDefinition schema. Schema loading is local
/// and evaluation cannot fetch remote references.
/// </summary>
public sealed class JsonBusinessModuleSchemaValidator : IBusinessModuleSchemaValidator
{
    private readonly JsonSchema _schema;

    public JsonBusinessModuleSchemaValidator(string schemaPath)
    {
        if (string.IsNullOrWhiteSpace(schemaPath))
            throw new ArgumentException("BusinessModule schema path is required.", nameof(schemaPath));
        var fullPath = Path.GetFullPath(schemaPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("BusinessModule definition schema was not found.", fullPath);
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
            "Could not locate definitions/schemas/remaining/business-module-definition.schema.json from the application base or working directory.");
    }

    public IReadOnlyList<BusinessModuleDiagnostic> Validate(JsonElement document)
    {
        var options = new EvaluationOptions
        {
            OutputFormat = OutputFormat.Hierarchical,
            RequireFormatValidation = false,
            ValidateAgainstMetaSchema = false
        };
        options.SchemaRegistry.Fetch = static uri => throw new InvalidOperationException(
            $"Offline BusinessModule schema resolution failed for '{uri}'.");

        var result = _schema.Evaluate(document, options);
        if (result.IsValid)
            return [];

        var diagnostics = new List<BusinessModuleDiagnostic>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CollectErrors(result, diagnostics, seen);
        return Array.AsReadOnly(diagnostics.ToArray());
    }

    private static void CollectErrors(
        EvaluationResults result,
        ICollection<BusinessModuleDiagnostic> diagnostics,
        ISet<string> seen)
    {
        if (result.IsValid)
            return;

        if (result.Errors is { Count: > 0 })
        {
            var path = result.InstanceLocation?.ToString();
            if (string.IsNullOrEmpty(path))
                path = "/";
            foreach (var error in result.Errors)
            {
                var message = $"BusinessModule schema validation failed at '{path}': {error.Key}.";
                var key = path + "\u001f" + error.Key;
                if (seen.Add(key))
                {
                    diagnostics.Add(new BusinessModuleDiagnostic(
                        BusinessModuleContractConstants.InvalidDefinition,
                        message,
                        path));
                }
            }
        }

        if (result.Details is not { Count: > 0 })
            return;

        foreach (var detail in result.Details)
        {
            if (detail is not null && !detail.IsValid)
                CollectErrors(detail, diagnostics, seen);
        }
    }
}
