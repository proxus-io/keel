using System.Globalization;
using System.Runtime.InteropServices;
using Keel.Metadata;

namespace Keel.Runtime.Query;

/// <summary>
/// A boxing-free, typed scalar tagged with its <see cref="DataType"/>. Used for SQL parameters, keyset cursor values
/// and criteria operands. The boxed "row value convention" (<see cref="ToObject"/>/<see cref="FromObject"/>) is:
/// String→string, Int32→int, Int64→long, Decimal→decimal, Double→double, Boolean→bool, Guid→Guid,
/// DateTime→DateTimeOffset (UTC), Date→DateOnly, Enum→int, Json→string (raw JSON text).
/// </summary>
public readonly struct TypedValue : IEquatable<TypedValue>
{
    [StructLayout(LayoutKind.Explicit)]
    private readonly struct Scalar
    {
        [FieldOffset(0)] public readonly long Int64;
        [FieldOffset(0)] public readonly double Double;
        [FieldOffset(0)] public readonly decimal Decimal;
        [FieldOffset(0)] public readonly Guid Guid;
        [FieldOffset(0)] public readonly DateTimeOffset DateTime;
        [FieldOffset(0)] public readonly DateOnly Date;
        [FieldOffset(0)] public readonly bool Boolean;

        public Scalar(long v) : this() => Int64 = v;
        public Scalar(double v) : this() => Double = v;
        public Scalar(decimal v) : this() => Decimal = v;
        public Scalar(Guid v) : this() => Guid = v;
        public Scalar(DateTimeOffset v) : this() => DateTime = v;
        public Scalar(DateOnly v) : this() => Date = v;
        public Scalar(bool v) : this() => Boolean = v;
    }

    private readonly string? _text;
    private readonly Scalar _scalar;

    private TypedValue(DataType type, bool isNull, string? text, Scalar scalar)
    {
        Type = type;
        IsNull = isNull;
        _text = text;
        _scalar = scalar;
    }

    public DataType Type { get; }
    public bool IsNull { get; }

    public static TypedValue Null(DataType type) => new(type, true, null, default);
    public static TypedValue String(string value) => new(DataType.String, false, value ?? throw new ArgumentNullException(nameof(value)), default);
    public static TypedValue Json(string rawJson) => new(DataType.Json, false, rawJson ?? throw new ArgumentNullException(nameof(rawJson)), default);
    public static TypedValue Int32(int value) => new(DataType.Int32, false, null, new Scalar(value));
    public static TypedValue Enum(int value) => new(DataType.Enum, false, null, new Scalar(value));
    public static TypedValue Int64(long value) => new(DataType.Int64, false, null, new Scalar(value));
    public static TypedValue Decimal(decimal value) => new(DataType.Decimal, false, null, new Scalar(value));
    public static TypedValue Double(double value) => new(DataType.Double, false, null, new Scalar(value));
    public static TypedValue Boolean(bool value) => new(DataType.Boolean, false, null, new Scalar(value));
    public static TypedValue Guid(Guid value) => new(DataType.Guid, false, null, new Scalar(value));
    public static TypedValue DateTime(DateTimeOffset value) => new(DataType.DateTime, false, null, new Scalar(value.ToUniversalTime()));
    public static TypedValue Date(DateOnly value) => new(DataType.Date, false, null, new Scalar(value));

    public string AsString => Expect(DataType.String, DataType.Json)._text!;
    public int AsInt32 => (int)Expect(DataType.Int32, DataType.Enum)._scalar.Int64;
    public long AsInt64 => Expect(DataType.Int64)._scalar.Int64;
    public decimal AsDecimal => Expect(DataType.Decimal)._scalar.Decimal;
    public double AsDouble => Expect(DataType.Double)._scalar.Double;
    public bool AsBoolean => Expect(DataType.Boolean)._scalar.Boolean;
    public Guid AsGuid => Expect(DataType.Guid)._scalar.Guid;
    public DateTimeOffset AsDateTime => Expect(DataType.DateTime)._scalar.DateTime;
    public DateOnly AsDate => Expect(DataType.Date)._scalar.Date;

    private TypedValue Expect(DataType a, DataType? b = null)
    {
        if (IsNull)
            throw new InvalidOperationException($"The {Type} value is NULL.");
        if (Type != a && Type != b)
            throw new InvalidOperationException($"The value is {Type}, not {a}.");
        return this;
    }

    /// <summary>Boxes the value following the row value convention (null for NULL).</summary>
    public object? ToObject()
    {
        if (IsNull) return null;
        return Type switch
        {
            DataType.String or DataType.Json => _text,
            DataType.Int32 or DataType.Enum => (int)_scalar.Int64,
            DataType.Int64 => _scalar.Int64,
            DataType.Decimal => _scalar.Decimal,
            DataType.Double => _scalar.Double,
            DataType.Boolean => _scalar.Boolean,
            DataType.Guid => _scalar.Guid,
            DataType.DateTime => _scalar.DateTime,
            DataType.Date => _scalar.Date,
            _ => throw new InvalidOperationException($"Unsupported data type {Type}."),
        };
    }

    /// <summary>Unboxes a row value (row value convention). Throws <see cref="InvalidOperationException"/> on a CLR type mismatch.</summary>
    public static TypedValue FromObject(DataType type, object? value) => value switch
    {
        null => Null(type),
        string s when type == DataType.String => String(s),
        string s when type == DataType.Json => Json(s),
        int i when type == DataType.Int32 => Int32(i),
        int i when type == DataType.Enum => Enum(i),
        long l when type == DataType.Int64 => Int64(l),
        decimal d when type == DataType.Decimal => Decimal(d),
        double d when type == DataType.Double => Double(d),
        bool b when type == DataType.Boolean => Boolean(b),
        Guid g when type == DataType.Guid => Guid(g),
        DateTimeOffset dt when type == DataType.DateTime => DateTime(dt),
        System.DateTime dt when type == DataType.DateTime => DateTime(new DateTimeOffset(
            dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : System.DateTime.SpecifyKind(dt, DateTimeKind.Utc))),
        DateOnly d when type == DataType.Date => Date(d),
        _ => throw new InvalidOperationException($"The value does not follow the row value convention for {type}."),
    };

    /// <summary>Invariant, culture-independent text (diagnostics and golden tests).</summary>
    public override string ToString()
    {
        if (IsNull) return "NULL";
        var inv = CultureInfo.InvariantCulture;
        return Type switch
        {
            DataType.String or DataType.Json => _text!,
            DataType.Int32 or DataType.Enum or DataType.Int64 => _scalar.Int64.ToString(inv),
            DataType.Decimal => _scalar.Decimal.ToString(inv),
            DataType.Double => _scalar.Double.ToString("R", inv),
            DataType.Boolean => _scalar.Boolean ? "true" : "false",
            DataType.Guid => _scalar.Guid.ToString("D"),
            DataType.DateTime => _scalar.DateTime.ToString("O", inv),
            DataType.Date => _scalar.Date.ToString("yyyy-MM-dd", inv),
            _ => "?",
        };
    }

    public bool Equals(TypedValue other)
    {
        if (Type != other.Type || IsNull != other.IsNull) return false;
        if (IsNull) return true;
        return Type switch
        {
            DataType.String or DataType.Json => string.Equals(_text, other._text, StringComparison.Ordinal),
            DataType.Int32 or DataType.Enum or DataType.Int64 => _scalar.Int64 == other._scalar.Int64,
            DataType.Decimal => _scalar.Decimal == other._scalar.Decimal,
            DataType.Double => _scalar.Double.Equals(other._scalar.Double),
            DataType.Boolean => _scalar.Boolean == other._scalar.Boolean,
            DataType.Guid => _scalar.Guid == other._scalar.Guid,
            DataType.DateTime => _scalar.DateTime.UtcTicks == other._scalar.DateTime.UtcTicks,
            DataType.Date => _scalar.Date == other._scalar.Date,
            _ => false,
        };
    }

    public override bool Equals(object? obj) => obj is TypedValue v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Type, IsNull, ToString());
    public static bool operator ==(TypedValue a, TypedValue b) => a.Equals(b);
    public static bool operator !=(TypedValue a, TypedValue b) => !a.Equals(b);
}
