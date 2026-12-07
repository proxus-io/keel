using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Keel.Metadata;
using Keel.Runtime.Query;

namespace Keel.Data.ClickHouse;

/// <summary>
/// Low-level ClickHouse RowBinary encoding (little-endian): String = LEB128 length + UTF-8 bytes; UUID = the two 64-bit
/// halves of the RFC 4122 big-endian form, each written little-endian; DateTime64(3) = Int64 milliseconds since the epoch;
/// Date32 = Int32 days since 1970-01-01; Decimal(18, s) = Int64 of value × 10^s; Bool = one byte; Nullable(T) = a prefix byte
/// (1 = NULL, 0 = value follows).
/// </summary>
public static class RowBinary
{
    public static void WriteUuid(IBufferWriter<byte> w, Guid value)
    {
        Span<byte> rfc = stackalloc byte[16];
        value.TryWriteBytes(rfc, bigEndian: true, out _);
        var span = w.GetSpan(16);
        BinaryPrimitives.WriteUInt64LittleEndian(span, BinaryPrimitives.ReadUInt64BigEndian(rfc));
        BinaryPrimitives.WriteUInt64LittleEndian(span[8..], BinaryPrimitives.ReadUInt64BigEndian(rfc[8..]));
        w.Advance(16);
    }

    public static void WriteString(IBufferWriter<byte> w, string value)
    {
        var length = Encoding.UTF8.GetByteCount(value);
        WriteVarUInt(w, (ulong)length);
        var span = w.GetSpan(length);
        Encoding.UTF8.GetBytes(value, span);
        w.Advance(length);
    }

    public static void WriteVarUInt(IBufferWriter<byte> w, ulong value)
    {
        var span = w.GetSpan(10);
        var i = 0;
        while (value >= 0x80)
        {
            span[i++] = (byte)(value | 0x80);
            value >>= 7;
        }
        span[i++] = (byte)value;
        w.Advance(i);
    }

    public static void WriteByte(IBufferWriter<byte> w, byte value)
    {
        w.GetSpan(1)[0] = value;
        w.Advance(1);
    }

    public static void WriteInt32(IBufferWriter<byte> w, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(w.GetSpan(4), value);
        w.Advance(4);
    }

    public static void WriteInt64(IBufferWriter<byte> w, long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(w.GetSpan(8), value);
        w.Advance(8);
    }

    public static void WriteDouble(IBufferWriter<byte> w, double value)
    {
        BinaryPrimitives.WriteDoubleLittleEndian(w.GetSpan(8), value);
        w.Advance(8);
    }

    public static void WriteDateTime64Ms(IBufferWriter<byte> w, DateTimeOffset value) => WriteInt64(w, value.ToUnixTimeMilliseconds());

    public static void WriteDate32(IBufferWriter<byte> w, DateOnly value) => WriteInt32(w, value.DayNumber - UnixEpochDayNumber);

    /// <summary>Decimal64 with <paramref name="scale"/>: the exact scaled integer (more fractional digits are rejected, not rounded).</summary>
    public static void WriteDecimal64(IBufferWriter<byte> w, decimal value, int scale)
    {
        var scaled = value * Pow10(scale);
        if (scaled != decimal.Truncate(scaled))
            throw new ArgumentException($"The value {value} has more than {scale} decimal places.", nameof(value));
        WriteInt64(w, checked((long)scaled));
    }

    private static readonly int UnixEpochDayNumber = new DateOnly(1970, 1, 1).DayNumber;

    private static decimal Pow10(int n)
    {
        var r = 1m;
        for (var i = 0; i < n; i++) r *= 10m;
        return r;
    }
}

/// <summary>
/// <see cref="IValueSink"/> writing one RowBinary row per entity: <see cref="BeginRow"/> writes <c>tenant_id</c>, then the
/// generated <c>entity.Write(sink)</c> writes every member in descriptor order (Nullable prefix for nullable members,
/// Enum as Int32, Json as String, LowCardinality(String) as String). Matches <see cref="ClickHouseDdl"/> column order.
/// </summary>
public sealed class RowBinarySink(EntityDescriptor entity, IBufferWriter<byte> output) : IValueSink
{
    private int _next = -1;

    public EntityDescriptor Entity { get; } = entity;
    public int Rows { get; private set; }

    /// <summary>Quoted column list of the INSERT: tenant_id first, then every member.</summary>
    public static IEnumerable<string> Columns(EntityDescriptor entity) =>
        [Runtime.Sql.ClickHouseDialect.Instance.Quote("tenant_id"), .. entity.Members.Select(m => Runtime.Sql.ClickHouseDialect.Instance.Quote(m.Column))];

    public void BeginRow(Guid tenantId)
    {
        if (_next >= 0 && _next != Entity.Members.Count) throw new InvalidOperationException("The previous row is incomplete.");
        RowBinary.WriteUuid(output, tenantId);
        _next = 0;
    }

    /// <summary>Abandons a partially written row (the caller discards the bytes written since <see cref="BeginRow"/>).</summary>
    public void AbortRow() => _next = -1;

    /// <summary>Completes the row; every member must have been written exactly once, in order.</summary>
    public void EndRow()
    {
        if (_next != Entity.Members.Count) throw new InvalidOperationException($"Row of '{Entity.Id}' is incomplete.");
        _next = -1;
        Rows++;
    }

    private MemberDescriptor Next(int member, DataType expected)
    {
        if (member != _next) throw new InvalidOperationException($"Members must be written in order (expected {_next}, got {member}).");
        var m = Entity.Members[member];
        if (m.DataType != expected && !(expected == DataType.Int32 && m.DataType == DataType.Enum)
            && !(expected == DataType.String && m.DataType == DataType.Json))
            throw new InvalidOperationException($"'{m.Id}' is {m.DataType}, not {expected}.");
        if (m.IsNullable) RowBinary.WriteByte(output, 0);
        _next++;
        return m;
    }

    public void WriteNull(int member)
    {
        if (member != _next) throw new InvalidOperationException($"Members must be written in order (expected {_next}, got {member}).");
        var m = Entity.Members[member];
        if (!m.IsNullable) throw new InvalidOperationException($"'{m.Id}' is not nullable.");
        RowBinary.WriteByte(output, 1);
        _next++;
    }

    public void WriteString(int member, string value)
    {
        Next(member, DataType.String);
        RowBinary.WriteString(output, value);
    }

    public void WriteInt32(int member, int value)
    {
        Next(member, DataType.Int32);
        RowBinary.WriteInt32(output, value);
    }

    public void WriteInt64(int member, long value)
    {
        Next(member, DataType.Int64);
        RowBinary.WriteInt64(output, value);
    }

    public void WriteDecimal(int member, decimal value)
    {
        var m = Next(member, DataType.Decimal);
        if ((m.Precision ?? 18) > 18) throw new NotSupportedException($"'{m.Id}': only Decimal(p ≤ 18) is supported in RowBinary.");
        RowBinary.WriteDecimal64(output, value, m.Scale ?? 4);
    }

    public void WriteDouble(int member, double value)
    {
        Next(member, DataType.Double);
        RowBinary.WriteDouble(output, value);
    }

    public void WriteBoolean(int member, bool value)
    {
        Next(member, DataType.Boolean);
        RowBinary.WriteByte(output, value ? (byte)1 : (byte)0);
    }

    public void WriteGuid(int member, Guid value)
    {
        Next(member, DataType.Guid);
        RowBinary.WriteUuid(output, value);
    }

    public void WriteDateTime(int member, DateTimeOffset value)
    {
        Next(member, DataType.DateTime);
        RowBinary.WriteDateTime64Ms(output, value);
    }

    public void WriteDate(int member, DateOnly value)
    {
        Next(member, DataType.Date);
        RowBinary.WriteDate32(output, value);
    }

    public void WriteJson(int member, string json)
    {
        Next(member, DataType.Json);
        RowBinary.WriteString(output, json);
    }

    /// <summary>Writes a typed value (e.g. from <c>EntityBody.ToTypedValues()</c>).</summary>
    public void Write(int member, in TypedValue value)
    {
        if (value.IsNull)
        {
            WriteNull(member);
            return;
        }
        switch (value.Type)
        {
            case DataType.String: WriteString(member, value.AsString); break;
            case DataType.Json: WriteJson(member, value.AsString); break;
            case DataType.Int32 or DataType.Enum: WriteInt32(member, value.AsInt32); break;
            case DataType.Int64: WriteInt64(member, value.AsInt64); break;
            case DataType.Decimal: WriteDecimal(member, value.AsDecimal); break;
            case DataType.Double: WriteDouble(member, value.AsDouble); break;
            case DataType.Boolean: WriteBoolean(member, value.AsBoolean); break;
            case DataType.Guid: WriteGuid(member, value.AsGuid); break;
            case DataType.DateTime: WriteDateTime(member, value.AsDateTime); break;
            case DataType.Date: WriteDate(member, value.AsDate); break;
            default: throw new ArgumentOutOfRangeException(nameof(value));
        }
    }
}
