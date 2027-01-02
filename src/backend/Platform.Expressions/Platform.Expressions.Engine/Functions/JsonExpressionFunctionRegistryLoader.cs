using System.Text.Json;
using LowCodePlatform.Expressions.Contracts;

namespace LowCodePlatform.Expressions.Engine.Functions;

/// <summary>
/// Loads a versioned Function Registry artifact into the immutable runtime registry.
/// The input must already have passed the frozen REM-CF-003 JSON Schema; this loader
/// independently rejects unknown/malformed members and never evaluates executable content.
/// </summary>
public static class JsonExpressionFunctionRegistryLoader
{
    private const string SchemaVersion = "1.0.0";

    private const string EmbeddedDefaultResource =
        "LowCodePlatform.Expressions.Engine.function-registry.1.0.0.json";

    /// <summary>
    /// Loads the repository-pinned registry artifact embedded in this assembly.
    /// Production callers must use this fixed artifact rather than request-supplied JSON.
    /// </summary>
    public static InMemoryExpressionFunctionRegistry LoadEmbeddedDefault()
    {
        using var stream = typeof(JsonExpressionFunctionRegistryLoader).Assembly
            .GetManifestResourceStream(EmbeddedDefaultResource)
            ?? throw new InvalidOperationException("The pinned expression function registry resource is missing.");
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var registry = Load(reader.ReadToEnd());
        if (registry.RegistryVersion != 1)
        {
            throw new InvalidOperationException("The embedded expression function registry version is not the pinned version.");
        }

        return registry;
    }

    /// <summary>
    /// SHA-256 digest of the exact embedded registry artifact bytes. Published computation
    /// snapshots pin this digest so a runtime cannot silently substitute a different registry
    /// with the same numeric version.
    /// </summary>
    public static string GetEmbeddedDefaultContentHash()
    {
        using var stream = typeof(JsonExpressionFunctionRegistryLoader).Assembly
            .GetManifestResourceStream(EmbeddedDefaultResource)
            ?? throw new InvalidOperationException("The pinned expression function registry resource is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(buffer.ToArray()));
    }

    public static InMemoryExpressionFunctionRegistry Load(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw InvalidRegistry();
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return Load(document.RootElement);
        }
        catch (JsonException)
        {
            throw InvalidRegistry();
        }
    }

    public static InMemoryExpressionFunctionRegistry Load(JsonElement document)
    {
        if (document.ValueKind != JsonValueKind.Object)
        {
            throw InvalidRegistry();
        }

        EnsureProperties(document, "schema_version", "registry_version", "functions");
        var schemaVersion = RequiredString(document, "schema_version");
        if (!string.Equals(schemaVersion, SchemaVersion, StringComparison.Ordinal))
        {
            throw InvalidRegistry();
        }

        var registryVersion = RequiredInt32(document, "registry_version");
        if (!document.TryGetProperty("functions", out var functionsElement)
            || functionsElement.ValueKind != JsonValueKind.Array
            || functionsElement.GetArrayLength() == 0)
        {
            throw InvalidRegistry();
        }

        var functions = new List<ExpressionFunctionDefinition>(functionsElement.GetArrayLength());
        foreach (var element in functionsElement.EnumerateArray())
        {
            functions.Add(ParseFunction(element));
        }

        try
        {
            return new InMemoryExpressionFunctionRegistry(registryVersion, functions);
        }
        catch (ArgumentException)
        {
            throw InvalidRegistry();
        }
    }

    private static ExpressionFunctionDefinition ParseFunction(JsonElement element)
    {
        EnsureProperties(
            element,
            "name",
            "version",
            "signature",
            "deterministic",
            "null_semantics",
            "mode_allowlist",
            "introduced_in",
            "deprecated_in",
            "description");

        var name = RequiredString(element, "name");
        var version = RequiredInt32(element, "version");
        if (!element.TryGetProperty("deterministic", out var deterministic)
            || deterministic.ValueKind != JsonValueKind.True)
        {
            throw InvalidRegistry();
        }

        var nullSemantics = RequiredString(element, "null_semantics") switch
        {
            "propagate" => ExpressionNullSemantics.Propagate,
            "skip" => ExpressionNullSemantics.Skip,
            "coalesce" => ExpressionNullSemantics.Coalesce,
            _ => throw InvalidRegistry()
        };

        if (!element.TryGetProperty("mode_allowlist", out var modesElement)
            || modesElement.ValueKind != JsonValueKind.Array
            || modesElement.GetArrayLength() == 0)
        {
            throw InvalidRegistry();
        }

        var modes = new HashSet<ComputedFieldMode>();
        foreach (var modeElement in modesElement.EnumerateArray())
        {
            if (modeElement.ValueKind != JsonValueKind.String)
            {
                throw InvalidRegistry();
            }

            var mode = modeElement.GetString() switch
            {
                "display" => ComputedFieldMode.Display,
                "query" => ComputedFieldMode.Query,
                "business" => ComputedFieldMode.Business,
                "stored" => ComputedFieldMode.Stored,
                _ => throw InvalidRegistry()
            };
            if (!modes.Add(mode))
            {
                throw InvalidRegistry();
            }
        }

        if (!element.TryGetProperty("signature", out var signature)
            || signature.ValueKind != JsonValueKind.Object)
        {
            throw InvalidRegistry();
        }

        EnsureProperties(signature, "parameters", "return_type");
        if (!signature.TryGetProperty("parameters", out var parametersElement)
            || parametersElement.ValueKind != JsonValueKind.Array
            || parametersElement.GetArrayLength() > 16)
        {
            throw InvalidRegistry();
        }

        var parameters = new List<ExpressionFunctionParameter>(parametersElement.GetArrayLength());
        foreach (var parameter in parametersElement.EnumerateArray())
        {
            EnsureProperties(parameter, "name", "type", "optional");
            var optional = false;
            if (parameter.TryGetProperty("optional", out var optionalElement))
            {
                if (optionalElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw InvalidRegistry();
                }

                optional = optionalElement.GetBoolean();
            }

            parameters.Add(new ExpressionFunctionParameter(
                RequiredString(parameter, "name"),
                ParseType(RequiredString(parameter, "type")),
                optional));
        }

        var introducedIn = RequiredString(element, "introduced_in");
        var deprecatedIn = OptionalString(element, "deprecated_in");
        var description = OptionalString(element, "description");

        return new ExpressionFunctionDefinition(
            name,
            version,
            parameters,
            ParseType(RequiredString(signature, "return_type")),
            Deterministic: true,
            nullSemantics,
            modes,
            introducedIn,
            deprecatedIn,
            description);
    }

    private static ExpressionTypeDescriptor ParseType(string value) => value switch
    {
        "string" => ExpressionTypeDescriptor.String,
        "integer" => ExpressionTypeDescriptor.Integer,
        "decimal" => ExpressionTypeDescriptor.Decimal,
        "number" => ExpressionTypeDescriptor.Number,
        "boolean" => ExpressionTypeDescriptor.Boolean,
        "date" => new ExpressionTypeDescriptor(ExpressionValueKind.Date),
        "datetime" => new ExpressionTypeDescriptor(ExpressionValueKind.DateTime),
        "money" => new ExpressionTypeDescriptor(ExpressionValueKind.Money),
        "quantity" => new ExpressionTypeDescriptor(ExpressionValueKind.Quantity),
        "any" => ExpressionTypeDescriptor.Any,
        _ => throw InvalidRegistry()
    };

    private static string RequiredString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw InvalidRegistry();
        }

        return value.GetString()!;
    }

    private static string? OptionalString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw InvalidRegistry();
        }

        return value.GetString();
    }

    private static int RequiredInt32(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var number))
        {
            throw InvalidRegistry();
        }

        return number;
    }

    private static void EnsureProperties(JsonElement element, params string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw InvalidRegistry();
        }

        var names = new HashSet<string>(allowed, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Contains(property.Name) || !seen.Add(property.Name))
            {
                throw InvalidRegistry();
            }
        }
    }

    private static ArgumentException InvalidRegistry() =>
        new("Function registry artifact is invalid or unsupported.");
}
