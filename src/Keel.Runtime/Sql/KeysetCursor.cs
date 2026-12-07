using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Json;
using Keel.Runtime.Query;

namespace Keel.Runtime.Sql;

/// <summary>
/// Opaque keyset cursors: base64url( version | HMAC-SHA256(key, binding | payload)[..16] | payload ), where the payload holds
/// the typed sort-key values of the last row (version 2 adds the tie count: how many rows with exactly these key values were
/// already returned — telemetry has no unique key) and the binding is a SHA-256 of (entity, canonical filter JSON, effective sort, tenant).
/// A cursor therefore cannot be forged, tampered with, or replayed against a different query, entity or tenant.
/// Configure the same key on every node (<see cref="SqlCompilerOptions.CursorKey"/>); the default is a random per-process key.
/// </summary>
public sealed class KeysetCursorCodec
{
    private const byte Version = 1;
    private const byte VersionWithTies = 2;
    private const int MacLength = 16;
    private readonly byte[] _key;

    public KeysetCursorCodec(ReadOnlySpan<byte> key)
    {
        if (key.Length < 32) throw new ArgumentException("The cursor key must be at least 32 bytes.", nameof(key));
        _key = key.ToArray();
    }

    /// <param name="scope">Extra identity of the row set (e.g. <c>Inventory.Product.Movements/{ownerId}</c> for a collection query), so a
    /// cursor cannot be replayed against another owner's collection.</param>
    public static byte[] Binding(EntityDescriptor entity, CriteriaNode? filter, IEnumerable<SortSpec> sort, Guid tenantId, string? scope = null)
    {
        var sb = new StringBuilder(entity.Id).Append('\n');
        if (scope is not null) sb.Append("scope:").Append(scope).Append('\n');
        sb.Append(filter is null ? "null" : CriteriaJson.ToJson(filter)).Append('\n');
        foreach (var s in sort) sb.Append(s.Field).Append(s.Descending ? " desc," : " asc,");
        sb.Append('\n').Append(tenantId.ToString("N"));
        return SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    public string Encode(ReadOnlySpan<byte> binding, IReadOnlyList<TypedValue> values, int ties = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ties);
        var buffer = new ArrayBufferWriter<byte>(64);
        buffer.Write([ties == 0 ? Version : VersionWithTies]);
        buffer.GetSpan(MacLength)[..MacLength].Clear();
        buffer.Advance(MacLength);
        buffer.Write([checked((byte)values.Count)]);
        foreach (var v in values) WriteValue(buffer, v);
        if (ties > 0)
        {
            Span<byte> count = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(count, ties);
            buffer.Write(count);
        }
        var bytes = buffer.WrittenSpan.ToArray();
        Mac(binding, bytes.AsSpan(1 + MacLength), bytes.AsSpan(1, MacLength));
        return Base64Url.EncodeToString(bytes);
    }

    /// <summary>Decodes and verifies a cursor without a tie count; throws <see cref="KeelQueryException"/> on any mismatch.</summary>
    public TypedValue[] Decode(string cursor, ReadOnlySpan<byte> binding, IReadOnlyList<(DataType Type, bool Nullable)> expected)
    {
        var values = Decode(cursor, binding, expected, out var ties);
        return ties == 0 ? values : throw Invalid();
    }

    /// <summary>Decodes and verifies a cursor; <paramref name="ties"/> is the number of rows equal to the key values that were
    /// already returned (0 for cursors of keyed entities). Throws <see cref="KeelQueryException"/> on any mismatch.</summary>
    public TypedValue[] Decode(string cursor, ReadOnlySpan<byte> binding, IReadOnlyList<(DataType Type, bool Nullable)> expected, out int ties)
    {
        ties = 0;
        byte[] bytes;
        try
        {
            bytes = Base64Url.DecodeFromChars(cursor);
        }
        catch (FormatException)
        {
            throw Invalid();
        }
        if (bytes.Length < 2 + MacLength || bytes[0] is not (Version or VersionWithTies)) throw Invalid();
        Span<byte> mac = stackalloc byte[MacLength];
        Mac(binding, bytes.AsSpan(1 + MacLength), mac);
        if (!CryptographicOperations.FixedTimeEquals(mac, bytes.AsSpan(1, MacLength))) throw Invalid();

        var span = bytes.AsSpan(1 + MacLength);
        if (span[0] != expected.Count) throw Invalid();
        span = span[1..];
        var values = new TypedValue[expected.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = ReadValue(ref span, expected[i].Type);
            if (values[i].IsNull && !expected[i].Nullable) throw Invalid();
        }
        if (bytes[0] == VersionWithTies)
        {
            if (span.Length < 4) throw Invalid();
            ties = BinaryPrimitives.ReadInt32LittleEndian(span);
            span = span[4..];
            if (ties <= 0) throw Invalid();
        }
        if (!span.IsEmpty) throw Invalid();
        return values;
    }

    private void Mac(ReadOnlySpan<byte> binding, ReadOnlySpan<byte> payload, Span<byte> destination)
    {
        var data = new byte[binding.Length + payload.Length];
        binding.CopyTo(data);
        payload.CopyTo(data.AsSpan(binding.Length));
        Span<byte> full = stackalloc byte[32];
        HMACSHA256.HashData(_key, data, full);
        full[..MacLength].CopyTo(destination);
    }

    private static KeelQueryException Invalid() => new("Invalid or expired cursor.");

    private static void WriteValue(ArrayBufferWriter<byte> w, TypedValue v)
    {
        if (v.IsNull)
        {
            w.Write([(byte)0]);
            return;
        }
        w.Write([(byte)(v.Type + 1)]);
        Span<byte> s = stackalloc byte[16];
        switch (v.Type)
        {
            case DataType.String or DataType.Json:
                var text = Encoding.UTF8.GetBytes(v.AsString);
                BinaryPrimitives.WriteInt32LittleEndian(s, text.Length);
                w.Write(s[..4]);
                w.Write(text);
                return;
            case DataType.Int32 or DataType.Enum: BinaryPrimitives.WriteInt32LittleEndian(s, v.AsInt32); w.Write(s[..4]); return;
            case DataType.Int64: BinaryPrimitives.WriteInt64LittleEndian(s, v.AsInt64); w.Write(s[..8]); return;
            case DataType.Double: BinaryPrimitives.WriteDoubleLittleEndian(s, v.AsDouble); w.Write(s[..8]); return;
            case DataType.Boolean: w.Write([v.AsBoolean ? (byte)1 : (byte)0]); return;
            case DataType.Guid: v.AsGuid.TryWriteBytes(s); w.Write(s); return;
            case DataType.DateTime: BinaryPrimitives.WriteInt64LittleEndian(s, v.AsDateTime.UtcTicks); w.Write(s[..8]); return;
            case DataType.Date: BinaryPrimitives.WriteInt32LittleEndian(s, v.AsDate.DayNumber); w.Write(s[..4]); return;
            case DataType.Decimal:
                Span<int> bits = stackalloc int[4];
                decimal.GetBits(v.AsDecimal, bits);
                for (var i = 0; i < 4; i++) BinaryPrimitives.WriteInt32LittleEndian(s[(i * 4)..], bits[i]);
                w.Write(s);
                return;
            default:
                throw new InvalidOperationException($"Unsupported cursor value type {v.Type}.");
        }
    }

    private static TypedValue ReadValue(ref Span<byte> s, DataType expected)
    {
        if (s.IsEmpty) throw Invalid();
        var tag = s[0];
        s = s[1..];
        if (tag == 0) return TypedValue.Null(expected);
        if (tag != (byte)(expected + 1)) throw Invalid();
        try
        {
            switch (expected)
            {
                case DataType.String or DataType.Json:
                    var len = BinaryPrimitives.ReadInt32LittleEndian(s);
                    if (len < 0 || len > s.Length - 4) throw Invalid();
                    var text = Encoding.UTF8.GetString(s.Slice(4, len));
                    s = s[(4 + len)..];
                    return expected == DataType.String ? TypedValue.String(text) : TypedValue.Json(text);
                case DataType.Int32: return TypedValue.Int32(Take(ref s, 4, BinaryPrimitives.ReadInt32LittleEndian(s)));
                case DataType.Enum: return TypedValue.Enum(Take(ref s, 4, BinaryPrimitives.ReadInt32LittleEndian(s)));
                case DataType.Int64: return TypedValue.Int64(Take(ref s, 8, BinaryPrimitives.ReadInt64LittleEndian(s)));
                case DataType.Double: return TypedValue.Double(Take(ref s, 8, BinaryPrimitives.ReadDoubleLittleEndian(s)));
                case DataType.Boolean: return TypedValue.Boolean(Take(ref s, 1, s[0] != 0));
                case DataType.Guid: return TypedValue.Guid(Take(ref s, 16, new Guid(s[..16])));
                case DataType.DateTime:
                    return TypedValue.DateTime(Take(ref s, 8, new DateTimeOffset(BinaryPrimitives.ReadInt64LittleEndian(s), TimeSpan.Zero)));
                case DataType.Date: return TypedValue.Date(Take(ref s, 4, DateOnly.FromDayNumber(BinaryPrimitives.ReadInt32LittleEndian(s))));
                case DataType.Decimal:
                    Span<int> bits = stackalloc int[4];
                    for (var i = 0; i < 4; i++) bits[i] = BinaryPrimitives.ReadInt32LittleEndian(s[(i * 4)..]);
                    return TypedValue.Decimal(Take(ref s, 16, new decimal(bits)));
                default:
                    throw Invalid();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException)
        {
            throw Invalid();
        }
    }

    private static T Take<T>(ref Span<byte> s, int count, T value)
    {
        s = s[count..];
        return value;
    }
}

/// <summary>Keyset paging state of a compiled row query (see <see cref="SqlCommandSpec"/>).</summary>
public sealed class KeysetPage
{
    private readonly KeysetCursorCodec _codec;
    private readonly byte[] _binding;

    private readonly TypedValue[]? _after;
    private readonly int _afterTies;

    internal KeysetPage(KeysetCursorCodec codec, byte[] binding, int take, IReadOnlyList<int> cursorColumns, IReadOnlyList<SqlColumn> columns,
        bool countsTies = false, TypedValue[]? after = null, int afterTies = 0)
    {
        _codec = codec;
        _binding = binding;
        Take = take;
        CursorColumns = cursorColumns;
        Columns = columns;
        CountsTies = countsTies;
        _after = after;
        _afterTies = afterTies;
    }

    /// <summary>
    /// True for entities without a unique key (telemetry): the keyset is inclusive and the statement skips (OFFSET) the rows equal to
    /// the cursor's key values that earlier pages already returned, so the <c>next</c> cursor must carry that tie count: create it
    /// with <see cref="CreateCursor(IReadOnlyList{TypedValue}, int)"/> and the number of trailing page rows equal to the last row's keys.
    /// </summary>
    public bool CountsTies { get; }

    /// <summary>Rows per page after clamping to [1, 1000].</summary>
    public int Take { get; }
    /// <summary>Indexes into <see cref="SqlCommandSpec.Columns"/> of the keyset keys (sort keys, then the entity key).</summary>
    public IReadOnlyList<int> CursorColumns { get; }
    private IReadOnlyList<SqlColumn> Columns { get; }

    /// <summary>Creates the <c>next</c> cursor from the last returned row (values in <see cref="SqlCommandSpec.Columns"/> order, row value
    /// convention), counting it as the only row of its tie group (see <see cref="CreateCursor(IReadOnlyList{TypedValue}, int)"/>).</summary>
    public string CreateCursor(IReadOnlyList<object?> row)
    {
        var values = new TypedValue[CursorColumns.Count];
        for (var i = 0; i < values.Length; i++)
        {
            var c = CursorColumns[i];
            values[i] = TypedValue.FromObject(Columns[c].DataType, row[c]);
        }
        return CreateCursor(values, 1);
    }

    /// <summary>Creates the cursor from typed key values (one per <see cref="CursorColumns"/> entry) of a keyed entity's last row.</summary>
    public string CreateCursor(IReadOnlyList<TypedValue> keyValues) => CreateCursor(keyValues, 1);

    /// <summary>
    /// Creates the cursor from the last returned row's key values. <paramref name="trailingTies"/> is the number of rows at the end of
    /// this page (≥ 1, including the last) whose key values all equal <paramref name="keyValues"/>; it matters only when
    /// <see cref="CountsTies"/>. When the whole page lies in the tie group the incoming cursor already started in, its count is added.
    /// </summary>
    public string CreateCursor(IReadOnlyList<TypedValue> keyValues, int trailingTies)
    {
        if (!CountsTies) return _codec.Encode(_binding, keyValues);
        ArgumentOutOfRangeException.ThrowIfLessThan(trailingTies, 1);
        var ties = trailingTies;
        if (_after is not null && keyValues.Count == _after.Length && keyValues.SequenceEqual(_after)) ties += _afterTies;
        return _codec.Encode(_binding, keyValues, ties);
    }
}
