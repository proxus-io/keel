using Keel.Metadata;

namespace Keel.Data;

/// <summary>
/// Typed, boxing-free write target addressed by member index. Implemented by the PostgreSQL parameter binder,
/// the ClickHouse RowBinary writer and the in-memory evaluator. Generated <see cref="IKeelEntityObject.Write"/>
/// calls exactly one method per member, in <see cref="EntityDescriptor.Members"/> order.
/// Enum members are written with <see cref="WriteInt32"/>; Json members with <see cref="WriteJson"/>.
/// </summary>
public interface IValueSink
{
    void WriteNull(int member);
    void WriteString(int member, string value);
    void WriteInt32(int member, int value);
    void WriteInt64(int member, long value);
    void WriteDecimal(int member, decimal value);
    void WriteDouble(int member, double value);
    void WriteBoolean(int member, bool value);
    void WriteGuid(int member, Guid value);
    /// <summary>Always UTC.</summary>
    void WriteDateTime(int member, DateTimeOffset value);
    void WriteDate(int member, DateOnly value);
    void WriteJson(int member, string json);
}

/// <summary>Typed read source addressed by member index (e.g. a DbDataReader with a member→ordinal map).</summary>
public interface IValueSource
{
    bool IsNull(int member);
    string GetString(int member);
    int GetInt32(int member);
    long GetInt64(int member);
    decimal GetDecimal(int member);
    double GetDouble(int member);
    bool GetBoolean(int member);
    Guid GetGuid(int member);
    DateTimeOffset GetDateTime(int member);
    DateOnly GetDate(int member);
    string GetJson(int member);
}

/// <summary>
/// Implemented by the generator on every <c>[Entity]</c>/<c>[Telemetry]</c> partial class (static abstract members:
/// no reflection, no expression trees, AOT-safe).
/// </summary>
public interface IKeelEntity<TSelf> : IKeelEntityObject where TSelf : class, IKeelEntity<TSelf>
{
    static abstract EntityDescriptor Descriptor { get; }
    EntityDescriptor IKeelEntityObject.Entity => TSelf.Descriptor;
    /// <summary>Materializes an instance; reads every member by index.</summary>
    static abstract TSelf Read(IValueSource source);
    // Write(IValueSink) and Assign(int, IValueSource) are inherited from IKeelEntityObject.

    /// <summary>A new instance (parameterless constructor and property initializers). Emitted by the generator.</summary>
    static virtual TSelf New() => throw new NotSupportedException($"{typeof(TSelf).Name} has no generated New().");

    /// <summary>Writes every calculated member (<see cref="EntityDescriptor.Calculated"/>) by its calculated index.</summary>
    void WriteCalculated(IValueSink sink) { }
}

/// <summary>Untyped, reflection-free access to the instances of one generated type (entity or parameters object).</summary>
public interface IEntityType
{
    EntityDescriptor Descriptor { get; }
    /// <summary>The CLR type, for type checks only (never used to create instances).</summary>
    Type ClrType { get; }
    object New();
    object Read(IValueSource source);
    void Write(object instance, IValueSink sink);
    void WriteCalculated(object instance, IValueSink sink);
}

/// <summary>
/// <see cref="IEntityType"/> over the static members of a generated type. Every closed instance is created by generated code
/// (<c>Type = new EntityType&lt;Product&gt;()</c>), so no generic type is ever constructed at runtime.
/// </summary>
public sealed class EntityType<T> : IEntityType where T : class, IKeelEntity<T>
{
    public EntityDescriptor Descriptor => T.Descriptor;
    public Type ClrType => typeof(T);
    public object New() => T.New();
    public object Read(IValueSource source) => T.Read(source);
    public void Write(object instance, IValueSink sink) => Cast(instance).Write(sink);
    public void WriteCalculated(object instance, IValueSink sink) => ((IKeelEntity<T>)Cast(instance)).WriteCalculated(sink);

    private static T Cast(object instance) => instance as T
        ?? throw new ArgumentException($"Expected {typeof(T).Name}, got {instance.GetType().Name}.", nameof(instance));
}
