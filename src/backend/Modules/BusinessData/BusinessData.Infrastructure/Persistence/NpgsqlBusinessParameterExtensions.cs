using Npgsql;
using NpgsqlTypes;

namespace LowCodePlatform.BusinessData.Infrastructure.Persistence;

internal static class NpgsqlBusinessParameterExtensions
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

    public static NpgsqlParameter AddNullableText(this NpgsqlCommand command, string name, string? value)
    {
        var parameter = new NpgsqlParameter(name, NpgsqlDbType.Text)
        {
            Value = value is not null ? value : DBNull.Value
        };
        command.Parameters.Add(parameter);
        return parameter;
    }

    public static NpgsqlParameter AddNullableTimestamp(this NpgsqlCommand command, string name, DateTimeOffset? value)
    {
        var parameter = new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.HasValue ? value.Value.ToUniversalTime() : DBNull.Value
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

    public static string? GetNullableString(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
