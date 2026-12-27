using System.Text;
using System.Text.RegularExpressions;
using LowCodePlatform.Query.Contracts;

namespace LowCodePlatform.Query.Application.Compilation;

/// <summary>
/// Database type hints attached to <see cref="CompiledSqlParameter"/> so that the infrastructure
/// executor can map them to provider parameter types without this project referencing the provider.
/// </summary>
internal static class SqlParameterHints
{
    public const string Uuid = "uuid";
    public const string UuidArray = "uuid[]";
    public const string Text = "text";
    public const string Numeric = "numeric";
    public const string Integer = "integer";
    public const string Bigint = "bigint";
    public const string Boolean = "boolean";
    public const string Timestamptz = "timestamptz";
}

/// <summary>
/// Secondary identifier whitelist. Every field id and table alias that reaches generated SQL
/// must pass these checks regardless of prior validation.
/// </summary>
internal static class SqlIdentifiers
{
    private static readonly Regex FieldIdPattern =
        new(@"^[a-z][a-z0-9_]{0,149}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TableAliasPattern =
        new(@"^r[0-9]{1,3}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string EnsureFieldId(string? fieldId, string context)
    {
        if (string.IsNullOrEmpty(fieldId) || !FieldIdPattern.IsMatch(fieldId))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                $"Field identifier '{fieldId}' in {context} must match ^[a-z][a-z0-9_]{{0,149}}$.");
        }

        return fieldId;
    }

    public static string EnsureTableAlias(string? alias, string context)
    {
        if (string.IsNullOrEmpty(alias) || !TableAliasPattern.IsMatch(alias))
        {
            throw QueryException.BadRequest(
                QueryErrorCodes.QuerySchemaInvalid,
                $"Table alias '{alias}' in {context} must be a controlled alias matching ^r[0-9]{{1,3}}$.");
        }

        return alias;
    }
}

/// <summary>
/// Escapes LIKE/ILIKE metacharacters (<c>\</c>, <c>%</c>, <c>_</c>) so user input is matched
/// literally when compiled with <c>ESCAPE '\'</c>.
/// </summary>
internal static class SqlLikeEscaper
{
    public static string Escape(string value)
    {
        var builder = new StringBuilder(value.Length + 4);
        foreach (var character in value)
        {
            if (character is '\\' or '%' or '_')
            {
                builder.Append('\\');
            }

            builder.Append(character);
        }

        return builder.ToString();
    }
}
