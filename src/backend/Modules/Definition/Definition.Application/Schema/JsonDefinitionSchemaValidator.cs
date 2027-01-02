using System.Text.Json;
using Json.Schema;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;

namespace LowCodePlatform.Definition.Application.Schema;

/// <summary>
/// Offline JSON Schema (Draft 2020-12) validator for definition documents.
/// Loads the frozen schemas from <c>definitions/schemas/</c> and resolves all
/// <c>$ref</c> references through the local <see cref="EvaluationOptions.SchemaRegistry"/>
/// without ever performing a network request.
/// </summary>
public sealed class JsonDefinitionSchemaValidator : IDefinitionSchemaValidator
{
    private const string SchemaFilePattern = "*.schema.json";
    private const string RootPath = "/";

    private const string EnvelopeSchemaId =
        "https://schemas.lowcode-platform.local/common/definition-envelope/1.0.0";
    private const string EntitySchemaV1_1Id =
        "https://schemas.lowcode-platform.local/definition/entity/1.1.0";

    private static readonly string[] RequiredSchemaIds =
    [
        EnvelopeSchemaId,
        "https://schemas.lowcode-platform.local/definition/application/1.0.0",
        "https://schemas.lowcode-platform.local/definition/field/1.0.0",
        "https://schemas.lowcode-platform.local/definition/entity/1.0.0",
        "https://schemas.lowcode-platform.local/definition/relationship/1.0.0",
        "https://schemas.lowcode-platform.local/definition/query-definition/1.0.0",
        "https://schemas.lowcode-platform.local/common/definition-envelope/1.1.0",
        "https://schemas.lowcode-platform.local/definition/field/1.1.0",
        EntitySchemaV1_1Id,
        "https://schemas.lowcode-platform.local/remaining/computed-field-definition/1.0.0-draft",
        "https://schemas.lowcode-platform.local/remaining/computation-expression-v2/1.0.0-draft"
    ];

    private static readonly IReadOnlyDictionary<string, string> SchemaIdByDefinitionType =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [DefinitionContractConstants.TypeApplication] =
                "https://schemas.lowcode-platform.local/definition/application/1.0.0",
            [DefinitionContractConstants.TypeEntity] =
                "https://schemas.lowcode-platform.local/definition/entity/1.0.0",
            [DefinitionContractConstants.TypeRelationship] =
                "https://schemas.lowcode-platform.local/definition/relationship/1.0.0",
            [DefinitionContractConstants.TypeQueryDefinition] =
                "https://schemas.lowcode-platform.local/definition/query-definition/1.0.0"
        };

    private readonly IReadOnlyList<(Uri SchemaUri, JsonSchema Schema)> _registeredSchemas;
    private readonly IReadOnlyDictionary<string, JsonSchema> _schemasById;

    public JsonDefinitionSchemaValidator(string schemasRootPath)
    {
        if (string.IsNullOrWhiteSpace(schemasRootPath))
        {
            throw new ArgumentException("Schemas root path must not be empty.", nameof(schemasRootPath));
        }

        SchemasRootPath = Path.GetFullPath(schemasRootPath);
        (_registeredSchemas, _schemasById) = LoadSchemas(SchemasRootPath);
    }

    public string SchemasRootPath { get; }

    /// <summary>
    /// Creates a validator that locates <c>definitions/schemas/</c> by walking up
    /// from the application base directory or current working directory.
    /// </summary>
    public static JsonDefinitionSchemaValidator CreateDefault()
        => new(FindSchemasRootPath());

    /// <summary>
    /// Locates the repository root (the directory containing <c>definitions/schemas</c>).
    /// </summary>
    public static string FindRepositoryRoot()
    {
        foreach (var startPath in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            if (string.IsNullOrWhiteSpace(startPath))
            {
                continue;
            }

            var directory = new DirectoryInfo(startPath);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(directory.FullName, "definitions", "schemas")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException(
            "Unable to locate the repository root containing 'definitions/schemas'. " +
            "Pass an explicit schemasRootPath to the JsonDefinitionSchemaValidator constructor.");
    }

    public ValidationResult Validate(string rawJson, string? expectedDefinitionType = null)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return InvalidJson("Definition document is empty; expected a JSON object.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            return InvalidJson($"Definition document is not valid JSON: {ex.Message}");
        }

        using (document)
        {
            return ValidateCore(document.RootElement, expectedDefinitionType);
        }
    }

    public ValidationResult Validate(JsonElement document, string? expectedDefinitionType = null)
    {
        if (document.ValueKind == JsonValueKind.Undefined)
        {
            return InvalidJson("Definition document is undefined.");
        }

        return ValidateCore(document, expectedDefinitionType);
    }

    private static string FindSchemasRootPath()
        => Path.Combine(FindRepositoryRoot(), "definitions", "schemas");

    private static (IReadOnlyList<(Uri SchemaUri, JsonSchema Schema)> RegisteredSchemas,
        IReadOnlyDictionary<string, JsonSchema> SchemasById) LoadSchemas(string schemasRootPath)
    {
        if (!Directory.Exists(schemasRootPath))
        {
            throw new DirectoryNotFoundException($"Schemas root directory not found: '{schemasRootPath}'.");
        }

        var files = Directory
            .EnumerateFiles(schemasRootPath, SchemaFilePattern, SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        if (files.Length == 0)
        {
            throw new InvalidOperationException(
                $"No schema files matching '{SchemaFilePattern}' were found under '{schemasRootPath}'.");
        }

        var registered = new List<(Uri SchemaUri, JsonSchema Schema)>(files.Length);
        var schemasById = new Dictionary<string, JsonSchema>(StringComparer.Ordinal);

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var schemaId = ReadSchemaId(file, text);

            if (!Uri.TryCreate(schemaId, UriKind.Absolute, out var schemaUri))
            {
                throw new InvalidOperationException(
                    $"Schema file '{file}' declares '$id' '{schemaId}', which is not an absolute URI.");
            }

            if (schemasById.ContainsKey(schemaId))
            {
                throw new InvalidOperationException(
                    $"Duplicate schema '$id' '{schemaId}' found in '{file}'.");
            }

            JsonSchema schema;
            try
            {
                schema = JsonSchema.FromText(text);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException(
                    $"Schema file '{file}' could not be parsed as a JSON Schema: {ex.Message}", ex);
            }

            registered.Add((schemaUri, schema));
            schemasById.Add(schemaId, schema);
        }

        foreach (var requiredSchemaId in RequiredSchemaIds)
        {
            if (!schemasById.ContainsKey(requiredSchemaId))
            {
                throw new InvalidOperationException(
                    $"Required schema '$id' '{requiredSchemaId}' was not found under '{schemasRootPath}'.");
            }
        }

        return (registered, schemasById);
    }

    private static string ReadSchemaId(string file, string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("$id", out var idElement)
                && idElement.ValueKind == JsonValueKind.String
                && idElement.GetString() is { Length: > 0 } schemaId)
            {
                return schemaId;
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"Schema file '{file}' is not valid JSON: {ex.Message}", ex);
        }

        throw new InvalidOperationException(
            $"Schema file '{file}' must declare a non-empty string '$id'.");
    }

    private ValidationResult ValidateCore(JsonElement document, string? expectedDefinitionType)
    {
        if (document.ValueKind != JsonValueKind.Object)
        {
            return FromSingle(new Diagnostic(
                DiagnosticCode.SchemaValidationFailed,
                DiagnosticSeverity.Error,
                null,
                RootPath,
                $"Definition document must be a JSON object, but was {document.ValueKind}."));
        }

        var definitionId = ReadStringProperty(document, "definition_id");

        if (expectedDefinitionType is not null
            && !DefinitionContractConstants.SupportedDefinitionTypes.Contains(expectedDefinitionType))
        {
            return FromSingle(new Diagnostic(
                DiagnosticCode.DefinitionTypeUnsupported,
                DiagnosticSeverity.Error,
                definitionId,
                "/definition_type",
                $"Expected definition type '{expectedDefinitionType}' is not supported. " +
                "Supported types: application, entity, relationship."));
        }

        var schemaVersion = DefinitionContractConstants.CurrentSchemaVersion;
        if (document.TryGetProperty("schema_version", out var versionElement))
        {
            schemaVersion = versionElement.ValueKind == JsonValueKind.String
                ? versionElement.GetString() ?? string.Empty
                : versionElement.GetRawText();
        }

        var declaredType = ReadStringProperty(document, "definition_type") ?? expectedDefinitionType;
        var definitionTypeShapeValid = !document.TryGetProperty("definition_type", out var declaredTypeElement)
            || declaredTypeElement.ValueKind == JsonValueKind.String;
        var declaredTypeSupported = declaredType is null
            || DefinitionContractConstants.SupportedDefinitionTypes.Contains(declaredType);
        var versionSupported = !definitionTypeShapeValid
            || !declaredTypeSupported
            || string.Equals(
                schemaVersion,
                DefinitionContractConstants.CurrentSchemaVersion,
                StringComparison.Ordinal)
            || (string.Equals(declaredType, DefinitionContractConstants.TypeEntity, StringComparison.Ordinal)
                && string.Equals(schemaVersion, DefinitionContractConstants.ComputedEntitySchemaVersion, StringComparison.Ordinal));
        if (!versionSupported)
        {
            var supported = string.Equals(declaredType, DefinitionContractConstants.TypeEntity, StringComparison.Ordinal)
                ? $"{DefinitionContractConstants.CurrentSchemaVersion}, {DefinitionContractConstants.ComputedEntitySchemaVersion}"
                : DefinitionContractConstants.CurrentSchemaVersion;
            return FromSingle(new Diagnostic(
                DiagnosticCode.SchemaVersionUnsupported,
                DiagnosticSeverity.Error,
                definitionId,
                "/schema_version",
                $"schema_version '{schemaVersion}' is not supported for definition type '{declaredType}'; supported: '{supported}'."));
        }

        string? documentType = null;
        if (document.TryGetProperty("definition_type", out var typeElement))
        {
            if (typeElement.ValueKind != JsonValueKind.String)
            {
                return FromSingle(new Diagnostic(
                    DiagnosticCode.DefinitionTypeUnsupported,
                    DiagnosticSeverity.Error,
                    definitionId,
                    "/definition_type",
                    "definition_type must be a string with one of the supported values: " +
                    "application, entity, relationship."));
            }

            documentType = typeElement.GetString();
            if (documentType is null
                || !DefinitionContractConstants.SupportedDefinitionTypes.Contains(documentType))
            {
                return FromSingle(new Diagnostic(
                    DiagnosticCode.DefinitionTypeUnsupported,
                    DiagnosticSeverity.Error,
                    definitionId,
                    "/definition_type",
                    $"definition_type '{documentType}' is not supported. " +
                    "Supported types: application, entity, relationship."));
            }

            if (expectedDefinitionType is not null
                && !string.Equals(documentType, expectedDefinitionType, StringComparison.Ordinal))
            {
                return FromSingle(new Diagnostic(
                    DiagnosticCode.DefinitionTypeUnsupported,
                    DiagnosticSeverity.Error,
                    definitionId,
                    "/definition_type",
                    $"definition_type '{documentType}' does not match the expected definition type " +
                    $"'{expectedDefinitionType}'."));
            }
        }

        var schema = ResolveSchema(documentType, expectedDefinitionType, schemaVersion);
        var options = CreateEvaluationOptions();

        EvaluationResults results;
        try
        {
            results = schema.Evaluate(document, options);
        }
        catch (Exception ex)
        {
            return FromSingle(new Diagnostic(
                DiagnosticCode.SchemaValidationFailed,
                DiagnosticSeverity.Error,
                definitionId,
                RootPath,
                $"Schema evaluation failed unexpectedly: {ex.Message}"));
        }

        if (results.IsValid)
        {
            return ValidationResult.Ok();
        }

        var diagnostics = new List<Diagnostic>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CollectErrors(results, definitionId, diagnostics, seen);

        if (diagnostics.Count == 0)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCode.SchemaValidationFailed,
                DiagnosticSeverity.Error,
                definitionId,
                RootPath,
                "Definition document failed schema validation."));
        }

        return ValidationResult.FromDiagnostics(diagnostics);
    }

    private EvaluationOptions CreateEvaluationOptions()
    {
        var options = new EvaluationOptions
        {
            OutputFormat = OutputFormat.Hierarchical,
            RequireFormatValidation = false,
            ValidateAgainstMetaSchema = false
        };

        // Every referenced schema is registered locally, so evaluation stays fully offline.
        // The fetch delegate is replaced with a failing one to guarantee no network fallback.
        options.SchemaRegistry.Fetch = static uri => throw new InvalidOperationException(
            $"Offline schema resolution failed: no schema is registered for '{uri}'.");

        foreach (var (schemaUri, schema) in _registeredSchemas)
        {
            options.SchemaRegistry.Register(schemaUri, schema);
        }

        return options;
    }

    private JsonSchema ResolveSchema(
        string? documentType,
        string? expectedDefinitionType,
        string schemaVersion)
    {
        var typeForSchema = documentType ?? expectedDefinitionType;
        if (string.Equals(typeForSchema, DefinitionContractConstants.TypeEntity, StringComparison.Ordinal)
            && string.Equals(schemaVersion, DefinitionContractConstants.ComputedEntitySchemaVersion, StringComparison.Ordinal))
        {
            return _schemasById[EntitySchemaV1_1Id];
        }

        if (typeForSchema is not null && SchemaIdByDefinitionType.TryGetValue(typeForSchema, out var schemaId))
            return _schemasById[schemaId];

        return _schemasById[EnvelopeSchemaId];
    }

    private static void CollectErrors(
        EvaluationResults result,
        string? definitionId,
        List<Diagnostic> diagnostics,
        HashSet<string> seen)
    {
        // Valid subtrees may contain failed "if" conditions that do not contribute to the
        // overall failure (e.g. type-specific allOf/if branches), so they are ignored.
        if (result.IsValid)
        {
            return;
        }

        if (result.Errors is { Count: > 0 })
        {
            var rawPath = result.InstanceLocation?.ToString() ?? string.Empty;
            var path = string.IsNullOrEmpty(rawPath) ? RootPath : rawPath;
            var schemaLocation = result.SchemaLocation?.ToString() ?? string.Empty;
            var isAdditionalProperties = schemaLocation.EndsWith("/additionalProperties", StringComparison.Ordinal);

            foreach (var error in result.Errors)
            {
                var message = BuildMessage(error.Key, error.Value, path, isAdditionalProperties);
                var dedupeKey = string.Concat(path, "\u001f", error.Key, "\u001f", message);
                if (seen.Add(dedupeKey))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCode.SchemaValidationFailed,
                        DiagnosticSeverity.Error,
                        definitionId,
                        path,
                        message));
                }
            }
        }

        if (result.Details is { Count: > 0 })
        {
            foreach (var detail in result.Details)
            {
                if (detail is null || detail.IsValid || IsConditionBranch(detail))
                {
                    continue;
                }

                CollectErrors(detail, definitionId, diagnostics, seen);
            }
        }
    }

    private static bool IsConditionBranch(EvaluationResults result)
    {
        if (IsIfKeywordPointer(result.EvaluationPath?.ToString()))
        {
            return true;
        }

        var schemaLocation = result.SchemaLocation?.ToString() ?? string.Empty;
        var fragmentIndex = schemaLocation.IndexOf('#');
        var fragment = fragmentIndex >= 0 ? schemaLocation[(fragmentIndex + 1)..] : string.Empty;
        return IsIfKeywordPointer(fragment);
    }

    private static bool IsIfKeywordPointer(string? pointer)
    {
        if (string.IsNullOrEmpty(pointer) || !pointer.EndsWith("/if", StringComparison.Ordinal))
        {
            return false;
        }

        var prefix = pointer[..^"/if".Length];
        var lastSlash = prefix.LastIndexOf('/');
        var parentSegment = lastSlash >= 0 ? prefix[(lastSlash + 1)..] : prefix;

        // A JSON property literally named "if" is addressed as /properties/if and is
        // not the "if" keyword of a schema.
        return parentSegment is not ("properties" or "patternProperties" or "dependentSchemas");
    }

    private static string BuildMessage(string keyword, string? rawMessage, string path, bool isAdditionalProperties)
    {
        if (isAdditionalProperties || string.IsNullOrEmpty(keyword))
        {
            var propertyName = ExtractLastPointerSegment(path);
            return propertyName is null
                ? "Unknown property is not allowed."
                : $"Unknown property '{propertyName}' is not allowed.";
        }

        if (string.IsNullOrWhiteSpace(rawMessage))
        {
            return $"Schema keyword '{keyword}' failed.";
        }

        if (string.Equals(keyword, "const", StringComparison.Ordinal))
        {
            return "Value must match the required constant value.";
        }

        return rawMessage;
    }

    private static string? ExtractLastPointerSegment(string path)
    {
        if (string.IsNullOrEmpty(path) || string.Equals(path, RootPath, StringComparison.Ordinal))
        {
            return null;
        }

        var lastSlash = path.LastIndexOf('/');
        var segment = lastSlash >= 0 ? path[(lastSlash + 1)..] : path;
        if (segment.Length == 0)
        {
            return null;
        }

        return segment.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
    }

    private static string? ReadStringProperty(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static ValidationResult InvalidJson(string message)
        => FromSingle(new Diagnostic(
            DiagnosticCode.SchemaJsonInvalid,
            DiagnosticSeverity.Error,
            null,
            RootPath,
            message));

    private static ValidationResult FromSingle(Diagnostic diagnostic)
        => ValidationResult.FromDiagnostics([diagnostic]);
}
