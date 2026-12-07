using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres;

/// <summary>Typed, boxing-free conversions between <see cref="TypedValue"/> and Npgsql parameters/readers.</summary>
public static class PgValues
{
    public static NpgsqlDbType DbType(DataType type) => type switch
    {
        DataType.String => NpgsqlDbType.Text,
        DataType.Int32 or DataType.Enum => NpgsqlDbType.Integer,
        DataType.Int64 => NpgsqlDbType.Bigint,
        DataType.Decimal => NpgsqlDbType.Numeric,
        DataType.Double => NpgsqlDbType.Double,
        DataType.Boolean => NpgsqlDbType.Boolean,
        DataType.Guid => NpgsqlDbType.Uuid,
        DataType.DateTime => NpgsqlDbType.TimestampTz,
        DataType.Date => NpgsqlDbType.Date,
        DataType.Json => NpgsqlDbType.Jsonb,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>A positional (unnamed), explicitly typed parameter.</summary>
    public static NpgsqlParameter Parameter(in TypedValue value)
    {
        if (value.IsNull) return Null(value.Type);
        return value.Type switch
        {
            DataType.String => new NpgsqlParameter<string> { TypedValue = value.AsString, NpgsqlDbType = NpgsqlDbType.Text },
            DataType.Json => new NpgsqlParameter<string> { TypedValue = value.AsString, NpgsqlDbType = NpgsqlDbType.Jsonb },
            DataType.Int32 or DataType.Enum => new NpgsqlParameter<int> { TypedValue = value.AsInt32, NpgsqlDbType = NpgsqlDbType.Integer },
            DataType.Int64 => new NpgsqlParameter<long> { TypedValue = value.AsInt64, NpgsqlDbType = NpgsqlDbType.Bigint },
            DataType.Decimal => new NpgsqlParameter<decimal> { TypedValue = value.AsDecimal, NpgsqlDbType = NpgsqlDbType.Numeric },
            DataType.Double => new NpgsqlParameter<double> { TypedValue = value.AsDouble, NpgsqlDbType = NpgsqlDbType.Double },
            DataType.Boolean => new NpgsqlParameter<bool> { TypedValue = value.AsBoolean, NpgsqlDbType = NpgsqlDbType.Boolean },
            DataType.Guid => new NpgsqlParameter<Guid> { TypedValue = value.AsGuid, NpgsqlDbType = NpgsqlDbType.Uuid },
            DataType.DateTime => new NpgsqlParameter<DateTimeOffset> { TypedValue = value.AsDateTime, NpgsqlDbType = NpgsqlDbType.TimestampTz },
            DataType.Date => new NpgsqlParameter<DateOnly> { TypedValue = value.AsDate, NpgsqlDbType = NpgsqlDbType.Date },
            _ => throw new ArgumentOutOfRangeException(nameof(value)),
        };
    }

    public static NpgsqlParameter Null(DataType type) => new() { Value = DBNull.Value, NpgsqlDbType = DbType(type) };

    /// <summary>The batch command of a compiled statement (positional <c>$n</c> parameters in ordinal order).</summary>
    public static NpgsqlBatchCommand Command(SqlCommandSpec spec)
    {
        var command = new NpgsqlBatchCommand(spec.Sql);
        foreach (var p in spec.Parameters) command.Parameters.Add(Parameter(p.Value));
        return command;
    }

    /// <summary>Reads one column with the typed getter of its <see cref="DataType"/> (jsonb as raw text).</summary>
    public static TypedValue Read(NpgsqlDataReader reader, int ordinal, DataType type)
    {
        if (reader.IsDBNull(ordinal)) return TypedValue.Null(type);
        return type switch
        {
            DataType.String => TypedValue.String(reader.GetFieldValue<string>(ordinal)),
            DataType.Json => TypedValue.Json(reader.GetFieldValue<string>(ordinal)),
            DataType.Int32 => TypedValue.Int32(reader.GetFieldValue<int>(ordinal)),
            DataType.Enum => TypedValue.Enum(reader.GetFieldValue<int>(ordinal)),
            DataType.Int64 => TypedValue.Int64(reader.GetFieldValue<long>(ordinal)),
            DataType.Decimal => TypedValue.Decimal(reader.GetFieldValue<decimal>(ordinal)),
            DataType.Double => TypedValue.Double(reader.GetFieldValue<double>(ordinal)),
            DataType.Boolean => TypedValue.Boolean(reader.GetFieldValue<bool>(ordinal)),
            DataType.Guid => TypedValue.Guid(reader.GetFieldValue<Guid>(ordinal)),
            DataType.DateTime => TypedValue.DateTime(reader.GetFieldValue<DateTimeOffset>(ordinal)),
            DataType.Date => TypedValue.Date(reader.GetFieldValue<DateOnly>(ordinal)),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
    }

    /// <summary>Reads the current row into <paramref name="destination"/> (one value per column, in column order).</summary>
    public static void ReadRow(NpgsqlDataReader reader, IReadOnlyList<SqlColumn> columns, Span<TypedValue> destination)
    {
        for (var i = 0; i < columns.Count; i++) destination[i] = Read(reader, i, columns[i].DataType);
    }
}
