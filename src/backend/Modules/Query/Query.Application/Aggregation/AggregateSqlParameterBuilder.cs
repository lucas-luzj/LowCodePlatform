using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Aggregation;

/// <summary>
/// Collects parameterized values for aggregate SQL compilation. Parameter names are generated
/// as <c>pN</c> and never collide with parameters emitted by the record-scope compiler.
/// </summary>
internal sealed class AggregateSqlParameterBuilder
{
    private readonly HashSet<string> _usedNames;
    private int _index;

    public AggregateSqlParameterBuilder(int parameterIndex, IEnumerable<CompiledSqlParameter> existing)
    {
        _index = parameterIndex;
        Parameters = [];
        _usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in existing)
        {
            Parameters.Add(parameter);
            _usedNames.Add(Normalize(parameter.Name));
        }
    }

    public List<CompiledSqlParameter> Parameters { get; }

    public string Add(object? value, string? dbTypeHint = null)
    {
        string name;
        do
        {
            _index++;
            name = $"p{_index}";
        }
        while (!_usedNames.Add(name));

        Parameters.Add(new CompiledSqlParameter(name, value, dbTypeHint ?? InferHint(value)));
        return "@" + name;
    }

    public void AddNamed(string name, object? value, string? dbTypeHint = null)
    {
        var normalized = Normalize(name);
        if (!_usedNames.Add(normalized))
        {
            throw new InvalidOperationException($"Duplicate SQL parameter name '{normalized}'.");
        }

        Parameters.Add(new CompiledSqlParameter(normalized, value, dbTypeHint ?? InferHint(value)));
    }

    private static string InferHint(object? value) => value switch
    {
        Guid => "uuid",
        bool => "boolean",
        int => "integer",
        long => "bigint",
        decimal => "numeric",
        DateTimeOffset => "timestamptz",
        string => "text",
        _ => "text"
    };

    private static string Normalize(string name) =>
        name.StartsWith('@') ? name[1..] : name;
}
