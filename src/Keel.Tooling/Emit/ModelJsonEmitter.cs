using System.Text;
using System.Text.Json;
using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>
/// Deterministic model JSON (<c>keel.model.g.json</c>): modules, role names and full entity/member metadata.
/// Consumed by front-end tests and tooling; written with <see cref="Utf8JsonWriter"/> (no reflection).
/// </summary>
public static class ModelJsonEmitter
{
    public static string Emit(ModelRegistry registry)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
            Write(w, registry);
        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    public static void Write(Utf8JsonWriter w, ModelRegistry registry)
    {
        w.WriteStartObject();
        w.WriteStartArray("modules");
        foreach (var module in registry.Modules)
        {
            w.WriteStartObject();
            w.WriteString("name", module.Name);
            Strings(w, "dependsOn", module.DependsOn);
            Strings(w, "roles", module.Roles.Select(r => r.Name));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("entities");
        foreach (var e in registry.Entities.OrderBy(e => e.Id, StringComparer.Ordinal)) WriteEntity(w, registry, e);
        w.WriteEndArray();
        if (registry.ParametersObjects.Count > 0)
        {
            w.WriteStartArray("parametersObjects");
            foreach (var p in registry.ParametersObjects.OrderBy(p => p.Id, StringComparer.Ordinal))
            {
                w.WriteStartObject();
                w.WriteString("id", p.Id);
                w.WriteString("name", p.Name);
                w.WriteString("caption", p.Caption);
                w.WriteStartArray("members");
                foreach (var m in p.Members) WriteMember(w, m);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void WriteEntity(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e)
    {
        w.WriteStartObject();
        w.WriteString("id", e.Id);
        w.WriteString("name", e.Name);
        w.WriteString("module", e.Module);
        w.WriteString("kind", e.Kind == EntityKind.Entity ? "entity" : "telemetry");
        w.WriteString("caption", e.Caption);
        w.WriteString("schema", e.Schema);
        w.WriteString("table", e.Table);
        if (e.Key is { } key) w.WriteString("key", key.Name); else w.WriteNull("key");
        w.WriteString("display", e.Display.Name);
        if (e.NavigationGroup is { } nav) w.WriteString("navigationGroup", nav); else w.WriteNull("navigationGroup");
        if (e.Kind == EntityKind.Telemetry)
        {
            w.WriteString("time", e.Members[e.TimeIndex].Name);
            Strings(w, "orderBy", e.OrderBy.Select(i => e.Members[i].Name));
            w.WriteNumber("ttlDays", e.TtlDays);
        }
        if (e.HierarchyParent is { } treeParent)
        {
            w.WriteStartObject("hierarchy");
            w.WriteString("parent", treeParent.Name);
            w.WriteNumber("maxDepth", e.Hierarchy!.MaxDepth);
            w.WriteEndObject();
        }
        w.WriteStartArray("members");
        foreach (var m in e.Members) WriteMember(w, m);
        w.WriteEndArray();
        if (e.Calculated.Count > 0)
        {
            w.WriteStartArray("calculated");
            foreach (var c in e.Calculated)
            {
                w.WriteStartObject();
                w.WriteString("id", c.Id);
                w.WriteString("name", c.Name);
                w.WriteString("dataType", DataTypeName(c.DataType));
                w.WriteString("caption", c.Caption);
                Strings(w, "dependsOn", c.DependsOn);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (e.UniqueKeys.Count > 0)
        {
            w.WriteStartArray("uniqueKeys");
            foreach (var u in e.UniqueKeys)
            {
                w.WriteStartObject();
                w.WriteString("name", u.Name);
                Strings(w, "members", u.Members);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (e.Rules.Count > 0)
        {
            w.WriteStartArray("rules");
            foreach (var r in e.Rules)
            {
                w.WriteStartObject();
                w.WriteString("id", r.Id);
                w.WriteString("criteria", r.Criteria);
                w.WriteString("message", r.Message);
                w.WriteString("context", r.Context == RuleContext.Delete ? "delete" : "save");
                if (r.Member is { } member) w.WriteString("member", member);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (e.Collections.Count > 0)
        {
            w.WriteStartArray("collections");
            foreach (var c in e.Collections)
            {
                w.WriteStartObject();
                w.WriteString("id", c.Id);
                w.WriteString("name", c.Name);
                w.WriteString("caption", c.Caption);
                w.WriteString("kind", c.Kind switch { CollectionKind.Aggregated => "aggregated", CollectionKind.ManyToMany => "manyToMany", _ => "oneToMany" });
                w.WriteString("entityId", c.ElementEntityId);
                if (c.InverseMember is { } inverse) w.WriteString("inverse", inverse);
                if (c.Link is { } link) w.WriteString("linkTable", link.Schema + "." + link.Table);
                w.WriteNumber("order", c.Order);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        var actions = registry.ActionsOf(e.Id).ToList();
        if (actions.Count > 0)
        {
            w.WriteStartArray("actions");
            foreach (var a in actions)
            {
                w.WriteStartObject();
                w.WriteString("id", a.Id);
                w.WriteString("caption", a.Caption);
                w.WriteString("selection", a.Selection.ToString().ToLowerInvariant());
                w.WriteString("kind", a.Kind switch { ActionKind.Popup => "popup", ActionKind.SingleChoice => "singleChoice", _ => "simple" });
                if (a.TargetCriteria is { } criteria) w.WriteString("targetCriteria", criteria);
                if (a.Parameters is { } parameters) w.WriteString("parameters", parameters.Id);
                if (a.Choices.Count > 0) Strings(w, "choices", a.Choices.Select(c => c.Value));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    private static void WriteMember(Utf8JsonWriter w, MemberDescriptor m)
    {
        w.WriteStartObject();
        w.WriteString("id", m.Id);
        w.WriteString("name", m.Name);
        w.WriteNumber("index", m.Index);
        w.WriteString("dataType", DataTypeName(m.DataType));
        w.WriteString("caption", m.Caption);
        w.WriteNumber("order", m.Order);
        Flag(w, "isKey", m.IsKey);
        Flag(w, "isNullable", m.IsNullable);
        Flag(w, "isRequired", m.IsRequired);
        Flag(w, "readOnly", m.ReadOnly);
        Flag(w, "hidden", m.Hidden);
        Flag(w, "lowCardinality", m.LowCardinality);
        w.WriteBoolean("filterable", m.Filterable);
        w.WriteBoolean("sortable", m.Sortable);
        w.WriteBoolean("groupable", m.Groupable);
        if (m.MaxLength is { } max) w.WriteNumber("maxLength", max);
        if (m.Precision is { } p) w.WriteNumber("precision", p);
        if (m.Scale is { } s) w.WriteNumber("scale", s);
        if (m.RangeMin is { } min) w.WriteNumber("rangeMin", min);
        if (m.RangeMax is { } rmax) w.WriteNumber("rangeMax", rmax);
        if (m.EditorAlias is { } alias) w.WriteString("editorAlias", alias);
        if (m.AutoNumber is { } auto)
        {
            w.WriteStartObject("autoNumber");
            if (auto.Pattern is { } pattern) w.WriteString("pattern", pattern);
            if (auto.Scope is { } scope) w.WriteString("scope", scope);
            w.WriteString("when", auto.When == AutoNumberWhen.OnTransition ? "onTransition" : "onCreate");
            if (auto.Transition is { } transition) w.WriteString("transition", transition);
            w.WriteEndObject();
        }
        if (m.ReferenceEntityId is { } target)
        {
            w.WriteString("reference", target);
            if (m.OnDelete != DeleteBehavior.Restrict) w.WriteString("onDelete", m.OnDelete == DeleteBehavior.Cascade ? "cascade" : "setNull");
        }
        if (m.EnumValues.Count > 0)
        {
            w.WriteStartArray("enumValues");
            foreach (var v in m.EnumValues)
            {
                w.WriteStartObject();
                w.WriteString("name", v.Name);
                w.WriteNumber("value", v.Value);
                w.WriteString("caption", v.Caption);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    public static string DataTypeName(DataType type) => type switch
    {
        DataType.String => "string",
        DataType.Int32 => "int32",
        DataType.Int64 => "int64",
        DataType.Decimal => "decimal",
        DataType.Double => "double",
        DataType.Boolean => "boolean",
        DataType.Guid => "guid",
        DataType.DateTime => "dateTime",
        DataType.Date => "date",
        DataType.Enum => "enum",
        DataType.Json => "json",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static void Flag(Utf8JsonWriter w, string name, bool value)
    {
        if (value) w.WriteBoolean(name, true);
    }

    private static void Strings(Utf8JsonWriter w, string name, IEnumerable<string> values)
    {
        w.WriteStartArray(name);
        foreach (var v in values) w.WriteStringValue(v);
        w.WriteEndArray();
    }
}
