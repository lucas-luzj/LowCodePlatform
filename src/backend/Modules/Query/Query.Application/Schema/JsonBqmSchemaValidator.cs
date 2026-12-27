using System.Text.Json;
using Json.Schema;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Query.Application.Abstractions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Schema;

/// <summary>
/// Offline JSON Schema (Draft 2020-12) validator for BQM query requests.
/// Loads <c>definitions/schemas/query/bqm-query.schema.json</c> from the repository and
/// replaces <see cref="SchemaRegistry.Fetch"/> with a failing delegate so that evaluation
/// can never fall back to a network request.
/// </summary>
public sealed class JsonBqmSchemaValidator : IBqmSchemaValidator
{
    private const string RootPath = "/";
    private const string RepositoryMarkerFile = "global.json";
    private static readonly string[] SchemaRelativeSegments = ["definitions", "schemas", "query", "bqm-query.schema.json"];

    private readonly JsonSchema _schema;
    private readonly Uri _schemaUri;

    public JsonBqmSchemaValidator(string schemaFilePath)
    {
        if (string.IsNullOrWhiteSpace(schemaFilePath))
        {
            throw new ArgumentException("BQM schema path must not be empty.", nameof(schemaFilePath));
        }

        SchemaFilePath = Path.GetFullPath(schemaFilePath);
        if (!File.Exists(SchemaFilePath))
        {
            throw new FileNotFoundException($"BQM schema file was not found: '{SchemaFilePath}'.", SchemaFilePath);
        }

        var schemaText = File.ReadAllText(SchemaFilePath);
        _schema = JsonSchema.FromText(schemaText);
        _schemaUri = new Uri(QueryContractConstants.SchemaId, UriKind.Absolute);
    }

    public string SchemaFilePath { get; }

    /// <summary>
    /// Creates a validator that locates the repository root by walking up from the
    /// application base directory or current working directory until <c>global.json</c>
    /// is found, then loads <c>definitions/schemas/query/bqm-query.schema.json</c>.
    /// </summary>
    public static JsonBqmSchemaValidator CreateDefault()
        => new(FindSchemaFilePath());

    public static string FindSchemaFilePath()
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
                var markerPath = Path.Combine(directory.FullName, RepositoryMarkerFile);
                if (File.Exists(markerPath))
                {
                    var schemaPath = Path.Combine(
                        [directory.FullName, .. SchemaRelativeSegments]);
                    if (File.Exists(schemaPath))
                    {
                        return schemaPath;
                    }

                    throw new FileNotFoundException(
                        $"Repository root '{directory.FullName}' does not contain the BQM schema at '{schemaPath}'.",
                        schemaPath);
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException(
            $"Unable to locate '{RepositoryMarkerFile}' to resolve '{string.Join('/', SchemaRelativeSegments)}'.");
    }

    public IReadOnlyList<Diagnostic> Validate(JsonElement queryJson)
    {
        if (queryJson.ValueKind == JsonValueKind.Undefined)
        {
            return [CreateDiagnostic(RootPath, "Query document is undefined.")];
        }

        EvaluationResults results;
        try
        {
            results = _schema.Evaluate(queryJson, CreateEvaluationOptions());
        }
        catch (Exception ex)
        {
            return [CreateDiagnostic(RootPath, $"Schema evaluation failed unexpectedly: {ex.Message}")];
        }

        if (results.IsValid)
        {
            return [];
        }

        var diagnostics = new List<Diagnostic>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CollectErrors(results, diagnostics, seen);

        if (diagnostics.Count == 0)
        {
            diagnostics.Add(CreateDiagnostic(RootPath, "Query document failed schema validation."));
        }

        return diagnostics;
    }

    private EvaluationOptions CreateEvaluationOptions()
    {
        var options = new EvaluationOptions
        {
            OutputFormat = OutputFormat.Hierarchical,
            RequireFormatValidation = false,
            ValidateAgainstMetaSchema = false
        };

        // The schema is fully self-contained (#/$defs/...), so no external fetch is ever valid.
        // Replacing Fetch with a throwing delegate guarantees evaluation stays offline.
        options.SchemaRegistry.Fetch = static uri => throw new InvalidOperationException(
            $"Offline schema resolution failed: no schema is registered for '{uri}'.");

        options.SchemaRegistry.Register(_schemaUri, _schema);
        return options;
    }

    private static void CollectErrors(
        EvaluationResults result,
        List<Diagnostic> diagnostics,
        HashSet<string> seen)
    {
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
                    diagnostics.Add(CreateDiagnostic(path, message));
                }
            }
        }

        if (result.Details is { Count: > 0 })
        {
            foreach (var detail in result.Details)
            {
                if (detail is null || detail.IsValid)
                {
                    continue;
                }

                CollectErrors(detail, diagnostics, seen);
            }
        }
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

    private static Diagnostic CreateDiagnostic(string path, string message)
        => new(
            QueryErrorCodes.QuerySchemaInvalid,
            DiagnosticSeverity.Error,
            DefinitionId: null,
            Path: path,
            Message: message);
}
