using System.Globalization;
using System.Text.Json;
using Keel.Metadata;

namespace Keel.Runtime.Dashboards.Query;

/// <summary>Where a variable is used with object ids: the entity whose readable objects the values must name.</summary>
public readonly record struct ParamUsage(string Param, string Entity);

/// <summary>
/// Dashboard variables in criteria (doc.ts <c>DashCriteria</c>): a comparison <c>{"field","op","param":"name"}</c> takes its value(s) from
/// the request's <c>variables</c> (<c>this</c> = the context object). <c>in</c> takes the list, a single-value operator the first value;
/// no value matches nothing (<c>{"const":false}</c>); the all-marker (<see cref="DashboardQueryLimits.AllMarker"/>) removes the condition
/// (<c>{"const":true}</c>). Values are typed by the compared member (numbers, booleans), so the list API validates them like literals.
/// A variable compared with a reference member (or the key) names objects: <see cref="CollectUsages"/> reports it so the caller keeps only
/// ids the viewer can read. Every other node is copied unchanged (the list API validates it).
/// </summary>
public static class DashboardParams
{
    private static readonly string[] SingleOps = ["eq", "ne", "lt", "le", "gt", "ge", "contains", "startsWith", "endsWith"];

    /// <summary>Supplies the values of <c>param</c> as used with objects of <c>entity</c> (null: not an object use); null = no values.</summary>
    public delegate IReadOnlyList<string>? ValueSource(string param, string? entity);

    /// <summary>The variables compared with object ids in <paramref name="filter"/> (reference members or the key of the entity).</summary>
    public static void CollectUsages(JsonElement filter, EntityDescriptor? entity, ModelRegistry registry, ICollection<ParamUsage> into)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(into);
        Walk(filter, entity, registry, (param, refEntity) =>
        {
            if (refEntity is not null) into.Add(new ParamUsage(param, refEntity));
        }, depth: 0);
    }

    /// <summary>Writes <paramref name="filter"/> with every variable reference substituted.</summary>
    public static void Write(Utf8JsonWriter w, JsonElement filter, EntityDescriptor? entity, ModelRegistry registry, ValueSource values)
    {
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(values);
        Rewrite(w, filter, entity, registry, values, 0);
    }

    /// <summary>The entity whose objects a member path names (reference target, or the entity itself for its key); null otherwise.</summary>
    public static string? ObjectEntity(EntityDescriptor entity, string path, ModelRegistry registry)
    {
        var (owner, leaf) = Resolve(entity, path, registry);
        if (leaf is null || owner is null) return null;
        if (leaf.ReferenceEntityId is { } target) return target;
        return leaf.IsKey ? owner.Id : null;
    }

    /// <summary>Walks a dotted member path through references; (null, null) when it does not resolve.</summary>
    public static (EntityDescriptor? Owner, MemberDescriptor? Leaf) Resolve(EntityDescriptor entity, string path, ModelRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(registry);
        var current = entity;
        var segments = path.Split('.');
        for (var i = 0; i < segments.Length; i++)
        {
            // Inner segments may name a reference without its "Id" ("Customer.Name" over CustomerId), as in the list query API.
            var member = current.FindMember(segments[i]) ?? (i < segments.Length - 1 ? ReferenceByName(current, segments[i]) : null);
            if (member is null) return (null, null);
            if (i == segments.Length - 1) return (current, member);
            if (member.ReferenceEntityId is not { } next || registry.Find(next) is not { } nextEntity) return (null, null);
            current = nextEntity;
        }
        return (null, null);
    }

    private static MemberDescriptor? ReferenceByName(EntityDescriptor entity, string name)
    {
        foreach (var m in entity.Members)
            if (m.ReferenceEntityId is not null && Keel.Runtime.Query.FieldResolver.ReferenceName(m) == name) return m;
        return null;
    }

    private static void Walk(JsonElement node, EntityDescriptor? entity, ModelRegistry registry, Action<string, string?> use, int depth)
    {
        if (depth > Json.JsonLimits.MaxDepth) throw new KeelQueryException("The filter is nested too deeply.");
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in node.EnumerateArray()) Walk(x, entity, registry, use, depth + 1);
            return;
        }
        if (node.ValueKind != JsonValueKind.Object) return;
        if (node.TryGetProperty("param", out var p) && p.ValueKind == JsonValueKind.String)
        {
            var field = node.TryGetProperty("field", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
            use(p.GetString()!, entity is not null && field is not null ? ObjectEntity(entity, field, registry) : null);
            return;
        }
        foreach (var prop in node.EnumerateObject())
        {
            if (prop.Name is "and" or "or" or "not") Walk(prop.Value, entity, registry, use, depth + 1);
            else if (prop.Name == "where") Walk(prop.Value, null, registry, use, depth + 1); // another entity: values are not typed or checked
        }
    }

    private static void Rewrite(Utf8JsonWriter w, JsonElement node, EntityDescriptor? entity, ModelRegistry registry, ValueSource values, int depth)
    {
        if (depth > Json.JsonLimits.MaxDepth) throw new KeelQueryException("The filter is nested too deeply.");
        if (node.ValueKind == JsonValueKind.Array)
        {
            w.WriteStartArray();
            foreach (var x in node.EnumerateArray()) Rewrite(w, x, entity, registry, values, depth + 1);
            w.WriteEndArray();
            return;
        }
        if (node.ValueKind != JsonValueKind.Object)
        {
            node.WriteTo(w);
            return;
        }
        if (node.TryGetProperty("param", out var p))
        {
            Substitute(w, node, p, entity, registry, values);
            return;
        }
        w.WriteStartObject();
        foreach (var prop in node.EnumerateObject())
        {
            w.WritePropertyName(prop.Name);
            if (prop.Name is "and" or "or" or "not") Rewrite(w, prop.Value, entity, registry, values, depth + 1);
            else if (prop.Name == "where") Rewrite(w, prop.Value, null, registry, values, depth + 1);
            else prop.Value.WriteTo(w);
        }
        w.WriteEndObject();
    }

    private static void Substitute(Utf8JsonWriter w, JsonElement node, JsonElement param, EntityDescriptor? entity, ModelRegistry registry,
        ValueSource values)
    {
        string? field = null, op = null;
        foreach (var prop in node.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "field" when prop.Value.ValueKind == JsonValueKind.String: field = prop.Value.GetString(); break;
                case "op" when prop.Value.ValueKind == JsonValueKind.String: op = prop.Value.GetString(); break;
                case "param": break;
                default: throw new KeelQueryException("A variable condition takes only 'field', 'op' and 'param'.");
            }
        }
        if (param.ValueKind != JsonValueKind.String || param.GetString() is not { Length: > 0 } name || field is null || op is null)
            throw new KeelQueryException("A variable condition needs 'field', 'op' and 'param'.");
        var single = Array.IndexOf(SingleOps, op) >= 0;
        if (!single && op != "in") throw new KeelQueryException($"Operator '{op}' cannot take a variable.");
        var (_, leaf) = entity is null ? (null, null) : Resolve(entity, field, registry);
        var list = values(name, entity is null ? null : ObjectEntity(entity, field, registry));
        if (list is not null && list.Contains(DashboardQueryLimits.AllMarker))
        {
            Const(w, true);
            return;
        }
        if (list is null || list.Count == 0)
        {
            Const(w, false);
            return;
        }
        w.WriteStartObject();
        w.WriteString("field", field);
        w.WriteString("op", op);
        if (single)
        {
            w.WritePropertyName("value");
            Value(w, list[0], leaf?.DataType);
        }
        else
        {
            w.WriteStartArray("values");
            foreach (var v in list) Value(w, v, leaf?.DataType);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void Const(Utf8JsonWriter w, bool value)
    {
        w.WriteStartObject();
        w.WriteBoolean("const", value);
        w.WriteEndObject();
    }

    /// <summary>A variable value typed for the member: numbers and booleans as JSON literals, everything else as a string.</summary>
    public static void Value(Utf8JsonWriter w, string value, DataType? type)
    {
        ArgumentNullException.ThrowIfNull(w);
        switch (type)
        {
            case DataType.Int32 or DataType.Int64 or DataType.Decimal or DataType.Double
                when decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d):
                w.WriteNumberValue(d);
                return;
            case DataType.Boolean when value is "true" or "false":
                w.WriteBooleanValue(value == "true");
                return;
            default:
                w.WriteStringValue(value);
                return;
        }
    }
}
