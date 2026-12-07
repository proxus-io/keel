using Keel.Data;
using Keel.Metadata;
using Keel.Runtime.Query;

namespace Keel.Runtime.Data;

public enum BodyMode : byte { Create, Update }

/// <summary>
/// A validated entity body: <see cref="Values"/> (row value convention, see <see cref="TypedValue"/>) and <see cref="Present"/>
/// flags, both indexed by member index. On create the key is always present (client value or <c>Guid.CreateVersion7()</c>).
/// </summary>
public sealed class EntityBody
{
    public EntityBody(EntityDescriptor entity, BodyMode mode, object?[] values, bool[] present)
    {
        if (values.Length != entity.Members.Count || present.Length != entity.Members.Count)
            throw new ArgumentException($"Expected {entity.Members.Count} values for '{entity.Id}'.");
        Entity = entity;
        Mode = mode;
        Values = values;
        Present = present;
    }

    public EntityDescriptor Entity { get; }
    public BodyMode Mode { get; }
    /// <summary>Submitted elements of aggregated collections (<c>"Lines": [..]</c>), saved with the object.</summary>
    public IReadOnlyList<AggregatedBody> Collections { get; init; } = [];
    public object?[] Values { get; }
    public bool[] Present { get; }

    public Guid? Key => Entity.KeyIndex >= 0 && Present[Entity.KeyIndex] && Values[Entity.KeyIndex] is Guid g ? g : null;

    public bool IsPresent(string member) => Entity.FindMember(member) is { } m && Present[m.Index];

    public object? this[string member] => Entity.FindMember(member) is { } m ? Values[m.Index] : throw new KeyNotFoundException(member);

    /// <summary>Server-side assignment (e.g. timestamps of ReadOnly members); marks the member present.</summary>
    public void Set(string member, object? value)
    {
        var m = Entity.FindMember(member) ?? throw new KeyNotFoundException(member);
        _ = TypedValue.FromObject(m.DataType, value); // type check
        Values[m.Index] = value;
        Present[m.Index] = true;
    }

    public TypedValue[] ToTypedValues()
    {
        var result = new TypedValue[Values.Length];
        for (var i = 0; i < result.Length; i++)
            result[i] = TypedValue.FromObject(Entity.Members[i].DataType, Values[i]);
        return result;
    }
}

/// <summary>
/// Captures the values a generated <see cref="Keel.Data.IKeelEntityObject.Write"/> emits, without boxing
/// (e.g. to insert a server-created entity through <c>SqlCompiler.BuildInsert</c>).
/// </summary>
public sealed class TypedValueSink(EntityDescriptor entity) : IValueSink
{
    public EntityDescriptor Entity { get; } = entity;
    public TypedValue[] Values { get; } = new TypedValue[entity.Members.Count];
    public bool[] Present { get; } = new bool[entity.Members.Count];

    private void Set(int member, TypedValue value)
    {
        Values[member] = value;
        Present[member] = true;
    }

    public void WriteNull(int member) => Set(member, TypedValue.Null(Entity.Members[member].DataType));
    public void WriteString(int member, string value) => Set(member, TypedValue.String(value));
    public void WriteInt32(int member, int value) =>
        Set(member, Entity.Members[member].DataType == DataType.Enum ? TypedValue.Enum(value) : TypedValue.Int32(value));
    public void WriteInt64(int member, long value) => Set(member, TypedValue.Int64(value));
    public void WriteDecimal(int member, decimal value) => Set(member, TypedValue.Decimal(value));
    public void WriteDouble(int member, double value) => Set(member, TypedValue.Double(value));
    public void WriteBoolean(int member, bool value) => Set(member, TypedValue.Boolean(value));
    public void WriteGuid(int member, Guid value) => Set(member, TypedValue.Guid(value));
    public void WriteDateTime(int member, DateTimeOffset value) => Set(member, TypedValue.DateTime(value));
    public void WriteDate(int member, DateOnly value) => Set(member, TypedValue.Date(value));
    public void WriteJson(int member, string json) => Set(member, TypedValue.Json(json));
}
