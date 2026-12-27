using System.Text.Json;
using LowCodePlatform.Definition.Application.Abstractions;
using LowCodePlatform.Definition.Contracts;
using LowCodePlatform.Definition.Domain.FieldTypes;

namespace LowCodePlatform.Definition.Application.Import;

/// <summary>
/// Outcome of a package import attempt. When validation fails no write transaction
/// is opened and <see cref="Application"/> / <see cref="Definitions"/> stay empty.
/// </summary>
public sealed record PackageImportResult(
    ValidationResult Validation,
    ApplicationRecord? Application,
    IReadOnlyList<StoredDefinitionRecord> Definitions)
{
    public bool Succeeded => Validation.Valid && Application is not null;
}

/// <summary>
/// Validates a complete definition package (schema + whole-package semantic pipeline)
/// and persists it atomically in a single PostgreSQL transaction.
/// </summary>
public sealed class DefinitionPackageImporter
{
    private const string RootPath = "/";
    private static readonly JsonSerializerOptions DocumentSerializerOptions = new(JsonSerializerDefaults.General);

    private readonly IDefinitionSchemaValidator _schemaValidator;
    private readonly IDefinitionValidator _semanticValidator;
    private readonly ICanonicalJsonHasher _hasher;
    private readonly IDefinitionRepository _definitions;
    private readonly IFieldTypeRegistry _fieldTypes;

    public DefinitionPackageImporter(
        IDefinitionSchemaValidator schemaValidator,
        IDefinitionValidator semanticValidator,
        ICanonicalJsonHasher hasher,
        IDefinitionRepository definitions,
        IFieldTypeRegistry fieldTypes)
    {
        ArgumentNullException.ThrowIfNull(schemaValidator);
        ArgumentNullException.ThrowIfNull(semanticValidator);
        ArgumentNullException.ThrowIfNull(hasher);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(fieldTypes);

        _schemaValidator = schemaValidator;
        _semanticValidator = semanticValidator;
        _hasher = hasher;
        _definitions = definitions;
        _fieldTypes = fieldTypes;
    }

    /// <summary>
    /// Validates and imports a package supplied as an in-memory list of definition documents.
    /// </summary>
    public Task<PackageImportResult> ImportAsync(
        IReadOnlyList<JsonElement> documents,
        Guid? createdBy = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documents);

        var entries = new List<(string? Source, JsonElement Document)>(documents.Count);
        foreach (var document in documents)
        {
            entries.Add((null, document));
        }

        return ImportEntriesAsync(entries, [], createdBy, cancellationToken);
    }

    /// <summary>
    /// Loads every <c>*.json</c> file under <paramref name="packageDirectory"/> in deterministic
    /// order and imports the package. Intended for integration tests and future CLI reuse.
    /// </summary>
    public async Task<PackageImportResult> ImportDirectoryAsync(
        string packageDirectory,
        Guid? createdBy = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);

        var diagnostics = new List<Diagnostic>();
        if (!Directory.Exists(packageDirectory))
        {
            diagnostics.Add(Error(
                DiagnosticCode.SchemaJsonInvalid,
                null,
                RootPath,
                $"Definition package directory '{packageDirectory}' does not exist."));
            return Failed(diagnostics);
        }

        var files = Directory
            .EnumerateFiles(packageDirectory, "*.json", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        if (files.Count == 0)
        {
            diagnostics.Add(Error(
                DiagnosticCode.ApplicationNotFound,
                null,
                RootPath,
                $"Definition package directory '{packageDirectory}' contains no JSON definition files."));
            return Failed(diagnostics);
        }

        var entries = new List<(string? Source, JsonElement Document)>(files.Count);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var raw = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
            try
            {
                using var parsed = JsonDocument.Parse(raw);
                entries.Add((Path.GetRelativePath(packageDirectory, file), parsed.RootElement.Clone()));
            }
            catch (JsonException exception)
            {
                diagnostics.Add(Error(
                    DiagnosticCode.SchemaJsonInvalid,
                    null,
                    RootPath,
                    $"Definition file '{Path.GetFileName(file)}' is not valid JSON: {exception.Message}"));
            }
        }

        if (entries.Count == 0)
        {
            return Failed(diagnostics);
        }

        return await ImportEntriesAsync(entries, diagnostics, createdBy, cancellationToken).ConfigureAwait(false);
    }

    private async Task<PackageImportResult> ImportEntriesAsync(
        IReadOnlyList<(string? Source, JsonElement Document)> entries,
        IReadOnlyList<Diagnostic> initialDiagnostics,
        Guid? createdBy,
        CancellationToken cancellationToken)
    {
        var diagnostics = new List<Diagnostic>(initialDiagnostics);

        if (entries.Count == 0)
        {
            diagnostics.Add(Error(
                DiagnosticCode.ApplicationNotFound,
                null,
                RootPath,
                "Definition package must contain exactly one application definition, but the package is empty."));
            return Failed(Deduplicate(diagnostics));
        }

        // 1. Full schema validation for every entry.
        var schemaValid = new bool[entries.Count];
        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var schemaResult = _schemaValidator.Validate(entries[index].Document);
            schemaValid[index] = schemaResult.Valid;
            diagnostics.AddRange(schemaResult.Diagnostics);
        }

        // 2. Deserialize entries so the whole-package context can be built.
        var documents = new List<DefinitionDocument>(entries.Count);
        for (var index = 0; index < entries.Count; index++)
        {
            DefinitionDocument? document;
            try
            {
                document = entries[index].Document.Deserialize<DefinitionDocument>(DocumentSerializerOptions);
            }
            catch (JsonException exception)
            {
                if (schemaValid[index])
                {
                    diagnostics.Add(Error(
                        DiagnosticCode.SchemaValidationFailed,
                        null,
                        RootPath,
                        $"Definition entry '{entries[index].Source ?? index.ToString(System.Globalization.CultureInfo.InvariantCulture)}' could not be deserialized: {exception.Message}"));
                }

                continue;
            }

            if (document is null)
            {
                if (schemaValid[index])
                {
                    diagnostics.Add(Error(
                        DiagnosticCode.SchemaValidationFailed,
                        null,
                        RootPath,
                        $"Definition entry '{entries[index].Source ?? index.ToString(System.Globalization.CultureInfo.InvariantCulture)}' could not be deserialized."));
                }

                continue;
            }

            documents.Add(document);
        }

        // 3. Completeness: the package must contain exactly one application definition.
        var applications = documents
            .Where(document => string.Equals(
                document.DefinitionType,
                DefinitionContractConstants.TypeApplication,
                StringComparison.Ordinal))
            .ToList();

        if (applications.Count == 0)
        {
            diagnostics.Add(Error(
                DiagnosticCode.ApplicationNotFound,
                null,
                RootPath,
                "Definition package must contain exactly one application definition, but none was found."));
        }
        else if (applications.Count > 1)
        {
            var primary = applications[0];
            foreach (var duplicate in applications.Skip(1))
            {
                diagnostics.Add(Error(
                    DiagnosticCode.ApplicationIdDuplicate,
                    duplicate.DefinitionId,
                    "definition_type",
                    $"Definition package must contain exactly one application definition, but found {applications.Count}.",
                    primary.DefinitionId));
            }
        }

        // 4. Every entry's application_id must match the package application.
        var packageApplicationId = applications.Count > 0
            ? applications[0].ApplicationId
            : documents.FirstOrDefault()?.ApplicationId;

        if (!string.IsNullOrEmpty(packageApplicationId))
        {
            foreach (var document in documents)
            {
                if (!string.Equals(document.ApplicationId, packageApplicationId, StringComparison.Ordinal))
                {
                    diagnostics.Add(Error(
                        DiagnosticCode.ApplicationContextMismatch,
                        document.DefinitionId,
                        "application_id",
                        $"Definition application_id '{document.ApplicationId}' does not match package application '{packageApplicationId}'.",
                        packageApplicationId));
                }
            }
        }

        // 5. Whole-package semantic validation (SV-001 ~ SV-015).
        if (documents.Count > 0)
        {
            var context = new DefinitionValidationContext
            {
                ApplicationId = packageApplicationId ?? string.Empty,
                Definitions = documents,
                FieldTypes = _fieldTypes
            };
            var semanticDiagnostics = await _semanticValidator
                .ValidateAsync(context, cancellationToken)
                .ConfigureAwait(false);
            diagnostics.AddRange(semanticDiagnostics);
        }

        var validationResult = ValidationResult.FromDiagnostics(Deduplicate(diagnostics));
        if (!validationResult.Valid)
        {
            // Never open a write transaction when any error-level diagnostic exists.
            return new PackageImportResult(validationResult, null, []);
        }

        // 6. All validation passed: compute canonical SHA-256 hashes.
        var applicationDefinition = applications[0];
        var applicationRecord = BuildApplicationRecord(applicationDefinition);
        var items = new List<(DefinitionDocument Document, string ContentHash)>(documents.Count);
        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add((document, _hasher.ComputeSha256(document.Content)));
        }

        // 7. Single-transaction atomic persistence; any failure rolls back everything.
        var records = await _definitions
            .ImportPackageAtomicAsync(applicationRecord, items, createdBy, cancellationToken)
            .ConfigureAwait(false);

        return new PackageImportResult(validationResult, applicationRecord, records);
    }

    private static ApplicationRecord BuildApplicationRecord(DefinitionDocument applicationDefinition)
    {
        var displayName = applicationDefinition.Name;
        if (applicationDefinition.Content.ValueKind == JsonValueKind.Object
            && applicationDefinition.Content.TryGetProperty("display_name", out var displayNameElement)
            && displayNameElement.ValueKind == JsonValueKind.String
            && displayNameElement.GetString() is { Length: > 0 } contentDisplayName)
        {
            displayName = contentDisplayName;
        }

        var now = DateTimeOffset.UtcNow;
        return new ApplicationRecord(
            Id: Guid.NewGuid(),
            ApplicationCode: applicationDefinition.ApplicationId,
            DisplayName: displayName,
            Description: applicationDefinition.Description,
            Status: "active",
            CreatedAt: now,
            CreatedBy: null,
            ModifiedAt: now,
            ModifiedBy: null);
    }

    private static PackageImportResult Failed(IReadOnlyList<Diagnostic> diagnostics) =>
        new(ValidationResult.FromDiagnostics(diagnostics), null, []);

    private static IReadOnlyList<Diagnostic> Deduplicate(IReadOnlyList<Diagnostic> diagnostics)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<Diagnostic>(diagnostics.Count);
        foreach (var diagnostic in diagnostics)
        {
            var key = string.Join(
                '\u001f',
                diagnostic.Code,
                diagnostic.DefinitionId ?? string.Empty,
                diagnostic.Path ?? string.Empty,
                diagnostic.RelatedDefinitionId ?? string.Empty);
            if (seen.Add(key))
            {
                result.Add(diagnostic);
            }
        }

        return result;
    }

    private static Diagnostic Error(
        string code,
        string? definitionId,
        string? path,
        string message,
        string? relatedDefinitionId = null) =>
        new(code, DiagnosticSeverity.Error, definitionId, path, message, relatedDefinitionId);
}
