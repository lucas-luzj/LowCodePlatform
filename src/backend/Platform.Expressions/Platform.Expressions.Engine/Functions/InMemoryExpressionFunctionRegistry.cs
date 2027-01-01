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
            if (!definitions.TryAdd(function.Name, function))
            {
                throw new ArgumentException("Function registry contains a duplicate function name.", nameof(functions));
            }
        }

        _functions = definitions;
    }

    public int RegistryVersion { get; }

    public bool TryGet(string name, out ExpressionFunctionDefinition? definition) =>
        _functions.TryGetValue(name, out definition);

    public IReadOnlyCollection<ExpressionFunctionDefinition> GetAll() =>
        _functions.Values.ToArray();

    private static void Validate(ExpressionFunctionDefinition? function)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (!FunctionNamePattern.IsMatch(function.Name)
            || function.Version < 1
            || !function.Deterministic
            || function.ModeAllowlist is null
            || function.ModeAllowlist.Count == 0
            || !SemanticVersionPattern.IsMatch(function.IntroducedIn)
            || (function.DeprecatedIn is not null && !SemanticVersionPattern.IsMatch(function.DeprecatedIn)))
        {
            throw new ArgumentException("Function registry entry violates the frozen deterministic function contract.", nameof(function));
        }

        if (function.Parameters is null || function.Parameters.Count > 16)
        {
            throw new ArgumentException("Function registry entry has an invalid parameter list.", nameof(function));
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var sawOptional = false;
        foreach (var parameter in function.Parameters)
        {
            if (parameter is null || !FunctionNamePattern.IsMatch(parameter.Name) || !names.Add(parameter.Name))
            {
                throw new ArgumentException("Function registry parameter is invalid or duplicated.", nameof(function));
            }

            if (parameter.Optional)
            {
                sawOptional = true;
            }
            else if (sawOptional)
            {
                throw new ArgumentException("Required parameters cannot follow optional parameters.", nameof(function));
            }
        }
    }
}
