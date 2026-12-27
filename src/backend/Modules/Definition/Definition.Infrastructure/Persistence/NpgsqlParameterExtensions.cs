using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.Definition.Infrastructure.Persistence;

internal static class NpgsqlParameterExtensions
{
    public static NpgsqlParameter AddNullableUuid(this NpgsqlCommand command, string name, Guid? value)
    {
        var parameter = new NpgsqlParameter(name, NpgsqlDbType.Uuid)
        {
            Value = value.HasValue ? value.Value : DBNull.Value
        };
        command.Parameters.Add(parameter);
        return parameter;
    }

    public static NpgsqlParameter AddNullableInt32(this NpgsqlCommand command, string name, int? value)
    {
        var parameter = new NpgsqlParameter(name, NpgsqlDbType.Integer)
        {
            Value = value.HasValue ? value.Value : DBNull.Value
        };
        command.Parameters.Add(parameter);
        return parameter;
    }

    public static NpgsqlParameter AddNullableText(this NpgsqlCommand command, string name, string? value)
    {
        var parameter = new NpgsqlParameter(name, NpgsqlDbType.Text)
        {
            Value = value is not null ? value : DBNull.Value
        };
        command.Parameters.Add(parameter);
        return parameter;
    }

    public static DateTimeOffset ReadUtcDateTimeOffset(this NpgsqlDataReader reader, int ordinal)
    {
        var value = reader.GetFieldValue<DateTime>(ordinal);
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    public static DateTimeOffset? ReadNullableUtcDateTimeOffset(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.ReadUtcDateTimeOffset(ordinal);

    public static Guid? GetNullableGuid(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetGuid(ordinal);

    public static int? GetNullableInt32(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
}
