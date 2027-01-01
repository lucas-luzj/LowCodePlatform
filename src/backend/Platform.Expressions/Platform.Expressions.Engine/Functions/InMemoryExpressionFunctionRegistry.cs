using System.Collections.Frozen;
using System.Text.RegularExpressions;
using LowCodePlatform.Expressions.Contracts;

namespace LowCodePlatform.Expressions.Engine.Functions;

/// <summary>
/// Immutable, versioned in-memory registry. Callers must load definitions from the frozen
/// Function Registry artifact; this class does not contain a second hard-coded function list.
/// </summary>
public sealed class InMemoryExpressionFunctionRegistry : IExpressionFunctionRegistry
{
    private static readonly Regex FunctionNamePattern = new(
        "^[a-z][a-z0-9_]{0,63}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SemanticVersionPattern = new(
        "^[0-9]+\\.[0-9]+\\.[0-9]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IReadOnlyDictionary<string, ExpressionFunctionDefinition> _functions;

    public InMemoryExpressionFunctionRegistry(
        int registryVersion,
        IEnumerable<ExpressionFunctionDefinition> functions)
    {
        if (registryVersion < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(registryVersion));
        }

        ArgumentNullException.ThrowIfNull(functions);
        RegistryVersion = registryVersion;

        var definitions = new Dictionary<string, ExpressionFunctionDefinition>(StringComparer.Ordinal);
        foreach (var function in functions)
        {
            Validate(function);
            var snapshot = function with
            {
                Parameters = Array.AsReadOnly(function.Parameters.ToArray()),
                ModeAllowlist = function.ModeAllowlist.ToFrozenSet()
            };

            if (!definitions.TryAdd(snapshot.Name, snapshot))
            {
                throw new ArgumentException("Function registry contains a duplicate function name.", nameof(functions));
            }
        }

        if (definitions.Count == 0)
        {
            throw new ArgumentException(
                "Function registry must contain at least one deterministic function.",
                nameof(functions));
        }

        _functions = definitions;
    }

    public int RegistryVersion { get; }

    public bool TryGet(string name, out ExpressionFunctionDefinition? definition) =>
        _functions.TryGetValue(name, out definition);

    public IReadOnlyCollection<ExpressionFunctionDefinition> GetAll() =>
        Array.AsReadOnly(_functions.Values
            .OrderBy(static function => function.Name, StringComparer.Ordinal)
            .ToArray());

    private static void Validate(ExpressionFunctionDefinition? function)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (string.IsNullOrEmpty(function.Name)
            || !FunctionNamePattern.IsMatch(function.Name)
            || function.Version < 1
            || !function.Deterministic
            || !Enum.IsDefined(function.NullSemantics)
            || function.ModeAllowlist is null
            || function.ModeAllowlist.Count == 0
            || function.ModeAllowlist.Any(static mode => !Enum.IsDefined(mode))
            || !SemanticVersionPattern.IsMatch(function.IntroducedIn)
            || (function.DeprecatedIn is not null && !SemanticVersionPattern.IsMatch(function.DeprecatedIn))
            || (function.Description is { Length: > 500 }))
        {
            throw new ArgumentException(
                "Function registry entry violates the frozen deterministic function contract.",
                nameof(function));
        }

        if (function.Parameters is null || function.Parameters.Count > 16)
        {
            throw new ArgumentException("Function registry entry has an invalid parameter list.", nameof(function));
        }

        ValidateFunctionType(function.ReturnType);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var sawOptional = false;
        foreach (var parameter in function.Parameters)
        {
            if (parameter is null
                || string.IsNullOrEmpty(parameter.Name)
                || !FunctionNamePattern.IsMatch(parameter.Name)
                || !names.Add(parameter.Name))
            {
                throw new ArgumentException(
                    "Function registry parameter is invalid or duplicated.",
                    nameof(function));
            }

            ValidateFunctionType(parameter.Type);
            if (parameter.Optional)
            {
                sawOptional = true;
            }
            else if (sawOptional)
            {
                throw new ArgumentException(
                    "Required parameters cannot follow optional parameters.",
                    nameof(function));
            }
        }
    }

    private static void ValidateFunctionType(ExpressionTypeDescriptor? type)
    {
        if (type is null
            || type.Kind is not (ExpressionValueKind.String
                or ExpressionValueKind.Integer
                or ExpressionValueKind.Decimal
                or ExpressionValueKind.Number
                or ExpressionValueKind.Boolean
                or ExpressionValueKind.Date
                or ExpressionValueKind.DateTime
                or ExpressionValueKind.Money
                or ExpressionValueKind.Quantity
                or ExpressionValueKind.Any))
        {
            throw new ArgumentException(
                "Function registry type is not allowed by the frozen value_type enum.");
        }

        if (type.Precision is < 1
            || type.Scale is < 0
            || (type.Precision is { } precision && type.Scale is { } scale && scale > precision)
            || (type.Scale is not null && type.Precision is null)
            || type.ElementType is not null)
        {
            throw new ArgumentException(
                "Function registry type has invalid precision, scale or element metadata.");
        }
    }
}
