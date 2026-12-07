using Keel.Metadata;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres;

/// <summary>
/// <see cref="IValueSink"/> producing one typed, positional <see cref="NpgsqlParameter{T}"/> per member (no boxing).
/// Used with generated <c>entity.Write(sink)</c> by <see cref="KeelRepository{T}"/>.
/// </summary>
public sealed class PostgresValueSink(EntityDescriptor entity) : IValueSink
{
    public EntityDescriptor Entity { get; } = entity;
    /// <summary>Parameters by member index (null until the member is written).</summary>
    public NpgsqlParameter?[] Parameters { get; } = new NpgsqlParameter?[entity.Members.Count];

    public bool IsNull(int member) => Parameters[member] is { Value: DBNull };

    public void WriteNull(int member) => Parameters[member] = PgValues.Null(Entity.Members[member].DataType);

    public void WriteString(int member, string value) => Parameters[member] = new NpgsqlParameter<string>
    {
        TypedValue = value,
        NpgsqlDbType = Entity.Members[member].DataType == DataType.Json ? NpgsqlDbType.Jsonb : NpgsqlDbType.Text,
    };

    public void WriteInt32(int member, int value) =>
        Parameters[member] = new NpgsqlParameter<int> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Integer };

    public void WriteInt64(int member, long value) =>
        Parameters[member] = new NpgsqlParameter<long> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Bigint };

    public void WriteDecimal(int member, decimal value) =>
        Parameters[member] = new NpgsqlParameter<decimal> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Numeric };

    public void WriteDouble(int member, double value) =>
        Parameters[member] = new NpgsqlParameter<double> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Double };

    public void WriteBoolean(int member, bool value) =>
        Parameters[member] = new NpgsqlParameter<bool> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Boolean };

    public void WriteGuid(int member, Guid value) =>
        Parameters[member] = new NpgsqlParameter<Guid> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Uuid };

    public void WriteDateTime(int member, DateTimeOffset value) =>
        Parameters[member] = new NpgsqlParameter<DateTimeOffset> { TypedValue = value.ToUniversalTime(), NpgsqlDbType = NpgsqlDbType.TimestampTz };

    public void WriteDate(int member, DateOnly value) =>
        Parameters[member] = new NpgsqlParameter<DateOnly> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Date };

    public void WriteJson(int member, string json) =>
        Parameters[member] = new NpgsqlParameter<string> { TypedValue = json, NpgsqlDbType = NpgsqlDbType.Jsonb };
}

/// <summary><see cref="IValueSource"/> over the current row of an <see cref="NpgsqlDataReader"/> with a member→ordinal map.</summary>
public sealed class DataReaderValueSource(NpgsqlDataReader reader, IReadOnlyList<int> ordinals) : IValueSource
{
    public bool IsNull(int member) => reader.IsDBNull(ordinals[member]);
    public string GetString(int member) => reader.GetFieldValue<string>(ordinals[member]);
    public int GetInt32(int member) => reader.GetFieldValue<int>(ordinals[member]);
    public long GetInt64(int member) => reader.GetFieldValue<long>(ordinals[member]);
    public decimal GetDecimal(int member) => reader.GetFieldValue<decimal>(ordinals[member]);
    public double GetDouble(int member) => reader.GetFieldValue<double>(ordinals[member]);
    public bool GetBoolean(int member) => reader.GetFieldValue<bool>(ordinals[member]);
    public Guid GetGuid(int member) => reader.GetFieldValue<Guid>(ordinals[member]);
    public DateTimeOffset GetDateTime(int member) => reader.GetFieldValue<DateTimeOffset>(ordinals[member]);
    public DateOnly GetDate(int member) => reader.GetFieldValue<DateOnly>(ordinals[member]);
    public string GetJson(int member) => reader.GetFieldValue<string>(ordinals[member]);
}
