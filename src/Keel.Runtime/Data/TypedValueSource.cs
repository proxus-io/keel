using System.Text.Json;
using Keel.Data;
using Keel.Metadata;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Data;

/// <summary>An <see cref="IValueSource"/> over typed values indexed by member index (materializes objects without reflection).</summary>
public sealed class TypedValueSource(IReadOnlyList<TypedValue> values) : IValueSource
{
    public bool IsNull(int member) => values[member].IsNull;
    public string GetString(int member) => values[member].AsString;
    public int GetInt32(int member) => values[member].AsInt32;
    public long GetInt64(int member) => values[member].AsInt64;
    public decimal GetDecimal(int member) => values[member].AsDecimal;
    public double GetDouble(int member) => values[member].AsDouble;
    public bool GetBoolean(int member) => values[member].AsBoolean;
    public Guid GetGuid(int member) => values[member].AsGuid;
    public DateTimeOffset GetDateTime(int member) => values[member].AsDateTime;
    public DateOnly GetDate(int member) => values[member].AsDate;
    public string GetJson(int member) => values[member].AsString;
}

/// <summary>Captures the values a generated <see cref="IKeelEntity{TSelf}.WriteCalculated"/> emits (index = calculated index).</summary>
public sealed class CalculatedValueSink(EntityDescriptor entity) : IValueSink
{
    public TypedValue[] Values { get; } = new TypedValue[entity.Calculated.Count];

    public void WriteNull(int member) => Values[member] = TypedValue.Null(entity.Calculated[member].DataType);
    public void WriteString(int member, string value) => Values[member] = TypedValue.String(value);
    public void WriteInt32(int member, int value) =>
        Values[member] = entity.Calculated[member].DataType == DataType.Enum ? TypedValue.Enum(value) : TypedValue.Int32(value);
    public void WriteInt64(int member, long value) => Values[member] = TypedValue.Int64(value);
    public void WriteDecimal(int member, decimal value) => Values[member] = TypedValue.Decimal(value);
    public void WriteDouble(int member, double value) => Values[member] = TypedValue.Double(value);
    public void WriteBoolean(int member, bool value) => Values[member] = TypedValue.Boolean(value);
    public void WriteGuid(int member, Guid value) => Values[member] = TypedValue.Guid(value);
    public void WriteDateTime(int member, DateTimeOffset value) => Values[member] = TypedValue.DateTime(value);
    public void WriteDate(int member, DateOnly value) => Values[member] = TypedValue.Date(value);
    public void WriteJson(int member, string json) => Values[member] = TypedValue.Json(json);
}

/// <summary>Object JSON of session objects and detail views, filtered by the caller's member read permissions.</summary>
public static class ObjectJson
{
    /// <summary>Snapshot of every member of <paramref name="instance"/> (generated Write, no reflection).</summary>
    public static TypedValue[] Snapshot(EntityDescriptor entity, object instance)
    {
        var type = entity.Type ?? throw new InvalidOperationException($"'{entity.Id}' has no generated type accessor.");
        var sink = new TypedValueSink(entity);
        type.Write(instance, sink);
        return sink.Values;
    }

    /// <summary>A new instance holding <paramref name="values"/> (generated Read).</summary>
    public static object Materialize(EntityDescriptor entity, IReadOnlyList<TypedValue> values) =>
        (entity.Type ?? throw new InvalidOperationException($"'{entity.Id}' has no generated type accessor.")).Read(new TypedValueSource(values));

    /// <summary>Calculated values of the object holding <paramref name="values"/> (empty when the entity has none).</summary>
    public static TypedValue[] Calculated(EntityDescriptor entity, IReadOnlyList<TypedValue> values)
    {
        if (entity.Calculated.Count == 0 || entity.Type is not { } type) return [];
        var sink = new CalculatedValueSink(entity);
        type.WriteCalculated(type.Read(new TypedValueSource(values)), sink);
        return sink.Values;
    }

    /// <summary>Writes the readable members (member order) and the readable calculated members as JSON properties (no braces).</summary>
    public static void WriteProperties(Utf8JsonWriter writer, EntityDescriptor entity, EntityPermissions permissions, IReadOnlyList<TypedValue> values)
    {
        foreach (var m in entity.Members)
        {
            if (!permissions.CanReadMember(m.Index)) continue;
            writer.WritePropertyName(m.Name);
            TypedValueJson.Write(writer, values[m.Index]);
        }
        WriteCalculated(writer, entity, permissions, values);
    }

    /// <summary>Writes the calculated members whose DependsOn members are all readable.</summary>
    public static void WriteCalculated(Utf8JsonWriter writer, EntityDescriptor entity, EntityPermissions permissions, IReadOnlyList<TypedValue> values)
    {
        if (entity.Calculated.Count == 0 || !entity.Calculated.Any(permissions.CanReadCalculated)) return;
        var calculated = Calculated(entity, values);
        foreach (var c in entity.Calculated)
        {
            if (!permissions.CanReadCalculated(c)) continue;
            writer.WritePropertyName(c.Name);
            TypedValueJson.Write(writer, calculated[c.Index]);
        }
    }
}
