using System.Text.Json;
using Keel.Metadata;

namespace Keel.Data;

/// <summary>
/// Untyped, reflection-free view of one instance of a generated <c>[Entity]</c> / <c>[Telemetry]</c> / parameters class: its
/// descriptor (<see cref="Entity"/>), member writes (<see cref="Write"/>) and single-member assignment (<see cref="Assign"/>, generated). Global logic
/// receives objects as this interface; <see cref="EntityValues"/> reads and sets members by <see cref="MemberDescriptor"/>.
/// </summary>
public interface IKeelEntityObject
{
    /// <summary>The descriptor of the object's type (the generated static <c>Descriptor</c>).</summary>
    EntityDescriptor Entity { get; }

    /// <summary>Writes every member by index (one call per member, in order).</summary>
    void Write(IValueSink sink);

    /// <summary>Sets member <paramref name="member"/> (descriptor index) from <paramref name="source"/>, reading only that index. Emitted by
    /// the generator; init-only members throw <see cref="NotSupportedException"/>.</summary>
    void Assign(int member, IValueSource source) =>
        throw new NotSupportedException($"{GetType().Name} has no generated Assign().");
}

/// <summary>
/// Reads and sets members of any generated object by descriptor (AOT-safe: generated accessors, no reflection). Values use the row value
/// convention: <see cref="string"/>, <see cref="int"/> (also enums), <see cref="long"/>, <see cref="decimal"/>, <see cref="double"/>,
/// <see cref="bool"/>, <see cref="Guid"/>, <see cref="DateTimeOffset"/> (UTC), <see cref="DateOnly"/>, JSON text; null when empty.
/// <code>
/// if (obj.Entity.FindMember("ModifiedAt") is { } at) obj.SetValue(at, ctx.Now);
/// </code>
/// </summary>
public static class EntityValues
{
    /// <summary>The current value of <paramref name="member"/> (row value convention; null when empty).</summary>
    public static object? GetValue(this IKeelEntityObject obj, MemberDescriptor member)
    {
        ArgumentNullException.ThrowIfNull(obj);
        Check(obj, member);
        var sink = new CaptureSink(member.Index);
        obj.Write(sink);
        return sink.Value;
    }

    /// <summary>The value of the member named <paramref name="name"/>; throws <see cref="ArgumentException"/> for an unknown name.</summary>
    public static object? GetValue(this IKeelEntityObject obj, string name) => obj.GetValue(Member(obj, name));

    /// <summary>
    /// Sets <paramref name="member"/> to <paramref name="value"/>. The value must match the member's <see cref="DataType"/> (an
    /// <see cref="int"/> or the enum value for enum members, <see cref="DateTimeOffset"/> or <see cref="DateTime"/> for date-time
    /// members, a JSON string or <see cref="JsonElement"/> for JSON members); null only for nullable members. Anything else throws
    /// <see cref="ArgumentException"/>. Inside OnCreated / OnSaving the change is trusted like any other logic change.
    /// </summary>
    public static void SetValue(this IKeelEntityObject obj, MemberDescriptor member, object? value)
    {
        ArgumentNullException.ThrowIfNull(obj);
        Check(obj, member);
        if (value is null && !member.IsNullable)
            throw new ArgumentException($"'{member.Id}' is not nullable.", nameof(value));
        var source = new BoxedSource(member, Normalize(member, value));
        obj.Assign(member.Index, source);
    }

    /// <summary>Sets the member named <paramref name="name"/>; throws <see cref="ArgumentException"/> for an unknown name.</summary>
    public static void SetValue(this IKeelEntityObject obj, string name, object? value) => obj.SetValue(Member(obj, name), value);

    private static MemberDescriptor Member(IKeelEntityObject obj, string name)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return obj.Entity.FindMember(name) ?? throw new ArgumentException($"'{obj.Entity.Id}' has no member '{name}'.", nameof(name));
    }

    private static void Check(IKeelEntityObject obj, MemberDescriptor member)
    {
        ArgumentNullException.ThrowIfNull(member);
        var members = obj.Entity.Members;
        if (member.Index < 0 || member.Index >= members.Count || !ReferenceEquals(members[member.Index], member))
            throw new ArgumentException($"'{member.Id}' is not a member of '{obj.Entity.Id}'.", nameof(member));
    }

    private static object? Normalize(MemberDescriptor m, object? value)
    {
        if (value is null) return null;
        object? result = m.DataType switch
        {
            DataType.String => value as string,
            DataType.Int32 => value as int?,
            DataType.Enum => value switch { int i => i, Enum e => Convert.ToInt32(e, System.Globalization.CultureInfo.InvariantCulture), _ => null },
            DataType.Int64 => value switch { long l => l, int i => (long)i, _ => null },
            DataType.Decimal => value switch { decimal d => d, int i => (decimal)i, long l => (decimal)l, _ => null },
            DataType.Double => value switch { double d => d, float f => (double)f, int i => (double)i, _ => null },
            DataType.Boolean => value as bool?,
            DataType.Guid => value as Guid?,
            DataType.DateTime => value switch
            {
                DateTimeOffset o => o.ToUniversalTime(),
                DateTime d => d.Kind == DateTimeKind.Local ? new DateTimeOffset(d.ToUniversalTime()) : new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)),
                _ => null,
            },
            DataType.Date => value as DateOnly?,
            DataType.Json => value switch { string s => s, JsonElement j => j.GetRawText(), _ => null },
            _ => null,
        };
        return result ?? throw new ArgumentException(
            $"A {value.GetType().Name} cannot be assigned to '{m.Id}' ({m.DataType}).", nameof(value));
    }

    /// <summary>A value source holding one (normalized) value at one index.</summary>
    private sealed class BoxedSource(MemberDescriptor member, object? value) : IValueSource
    {
        private T Get<T>(int index) => index == member.Index && value is T v ? v
            : throw new InvalidOperationException($"Unexpected read of member {index} ({typeof(T).Name}) while assigning '{member.Id}'.");
        public bool IsNull(int index) => index == member.Index ? value is null : throw new InvalidOperationException("Unexpected member read.");
        public string GetString(int index) => Get<string>(index);
        public int GetInt32(int index) => Get<int>(index);
        public long GetInt64(int index) => Get<long>(index);
        public decimal GetDecimal(int index) => Get<decimal>(index);
        public double GetDouble(int index) => Get<double>(index);
        public bool GetBoolean(int index) => Get<bool>(index);
        public Guid GetGuid(int index) => Get<Guid>(index);
        public DateTimeOffset GetDateTime(int index) => Get<DateTimeOffset>(index);
        public DateOnly GetDate(int index) => Get<DateOnly>(index);
        public string GetJson(int index) => Get<string>(index);
    }

    /// <summary>A sink keeping the value written at one index.</summary>
    private sealed class CaptureSink(int index) : IValueSink
    {
        public object? Value { get; private set; }
        private void Set(int member, object? value) { if (member == index) Value = value; }
        public void WriteNull(int member) => Set(member, null);
        public void WriteString(int member, string value) => Set(member, value);
        public void WriteInt32(int member, int value) => Set(member, value);
        public void WriteInt64(int member, long value) => Set(member, value);
        public void WriteDecimal(int member, decimal value) => Set(member, value);
        public void WriteDouble(int member, double value) => Set(member, value);
        public void WriteBoolean(int member, bool value) => Set(member, value);
        public void WriteGuid(int member, Guid value) => Set(member, value);
        public void WriteDateTime(int member, DateTimeOffset value) => Set(member, value);
        public void WriteDate(int member, DateOnly value) => Set(member, value);
        public void WriteJson(int member, string json) => Set(member, json);
    }
}
