using System.Text.Json;
using Keel.Logic;
using Keel.Metadata;
using Keel.Runtime.Data;
using Keel.Runtime.I18n;
using Keel.Runtime.Json;
using Keel.Runtime.Security;
using Keel.Security;

namespace Keel.AspNetCore.Meta;

/// <summary>
/// Meta of business logic: calculated members (in <c>members</c>, <c>calculated: true</c>, read-only, never filterable / sortable /
/// groupable, only when every DependsOn member is readable) and the entity's <c>actions</c> the caller may run:
/// <code>
/// "actions":[{ "id","name","caption","selection":"none|single|multiple","kind":"simple|popup|singleChoice","requiredOperation":"read|write",
///   "confirmation"?, "category"?, "categoryCaption"?, "icon"?, "order", "choices"?:[{"value","caption"}],
///   "parameters"?:{ "id","caption","members":[{ member meta + "default" }] } }]
/// </code>
/// TargetCriteria is not published: the server evaluates it per object (<c>$actions</c> of get-by-id, 400 <c>invalidIds</c> on run).
/// State machine transitions are actions with <c>"transition":{"machine","from":[state names],"to","requireReason"}</c> (guards are not
/// published); the entity lists its machines when the state member is readable:
/// <code>
/// "stateMachines":[{ "id","name","member","initial","states":[{"value" (enum name),"number" (enum value, as in objects),"caption","color"?,"final"}] }]
/// </code>
/// and the state member carries <c>"stateMachine": id</c> (its <c>canWrite</c>/<c>canCreate</c> are false unless the caller may set it).
/// </summary>
internal static class MetaLogicWriter
{
    /// <summary>
    /// <c>collections</c>: the collections the caller can read (CanReadCollection, when the owner is readable), by display order:
    /// <c>{id, name, caption, kind: oneToMany|aggregated|manyToMany, entityId, inverse?, order}</c>. Omitted when none.
    /// </summary>
    public static void WriteCollections(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e, EffectivePermissions permissions, TextSource text)
    {
        if (!permissions.For(e).CanRead) return;
        var visible = e.Collections.Where(permissions.CanReadCollection).OrderBy(c => c.Order).ToList();
        if (visible.Count == 0) return;
        w.WriteStartArray("collections");
        foreach (var c in visible)
        {
            w.WriteStartObject();
            w.WriteString("id", c.Id);
            w.WriteString("name", c.Name);
            w.WriteString("caption", text.Collection(c));
            w.WriteString("kind", c.Kind switch
            {
                CollectionKind.Aggregated => "aggregated",
                CollectionKind.ManyToMany => "manyToMany",
                _ => "oneToMany",
            });
            w.WriteString("entityId", registry.Get(c.ElementEntityId).Id);
            if (c.InverseMember is { } inverse) w.WriteString("inverse", inverse);
            w.WriteNumber("order", c.Order);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    public static void WriteCalculatedMembers(Utf8JsonWriter w, EntityDescriptor e, EntityPermissions p, TextSource text)
    {
        foreach (var c in e.Calculated.Where(p.CanReadCalculated).OrderBy(c => c.Order))
        {
            w.WriteStartObject();
            w.WriteString("id", c.Id);
            w.WriteString("name", c.Name);
            w.WriteString("dataType", MetaWriter.DataTypeName(c.DataType));
            w.WriteString("caption", text.Calculated(c));
            w.WriteNumber("order", c.Order);
            w.WriteBoolean("required", false);
            w.WriteBoolean("nullable", c.IsNullable);
            w.WriteBoolean("readOnly", true);
            w.WriteBoolean("calculated", true);
            w.WriteStartArray("dependsOn");
            foreach (var d in c.DependsOn) w.WriteStringValue(d);
            w.WriteEndArray();
            if (c.Scale is { } scale) w.WriteNumber("scale", scale);
            w.WriteBoolean("filterable", false);
            w.WriteBoolean("sortable", false);
            w.WriteBoolean("groupable", false);
            WriteEnumValues(w, c.Id, c.EnumValues, text);
            w.WriteBoolean("canRead", true);
            w.WriteBoolean("canWrite", false);
            w.WriteBoolean("canCreate", false);
            w.WriteEndObject();
        }
    }

    public static void WriteActions(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e, EffectivePermissions permissions, TextSource text)
    {
        w.WriteStartArray("actions");
        if (e.Kind == EntityKind.Entity && permissions.For(e).CanRead)
        {
            var p = permissions.For(e);
            foreach (var a in registry.ActionsOf(e.Id).Where(permissions.CanExecute))
                WriteAction(w, a, text, a.Transition is { } t && p.CanReadMember(t.Machine.MemberIndex));
        }
        w.WriteEndArray();
    }

    /// <summary>Top-level <c>"appActions"</c>: the app actions (<c>{Module}.App.{Method}</c>) the caller may run (deny by default), ordered
    /// by order then id; omitted when there is none.</summary>
    public static void WriteAppActions(Utf8JsonWriter w, ModelRegistry registry, EffectivePermissions permissions, TextSource text)
    {
        var actions = registry.AppActions.Where(permissions.CanExecute).OrderBy(a => a.Order).ThenBy(a => a.Id, StringComparer.Ordinal).ToList();
        if (actions.Count == 0) return;
        w.WriteStartArray("appActions");
        foreach (var a in actions) WriteAction(w, a, text, transition: false);
        w.WriteEndArray();
    }

    /// <param name="transition">Write the transition block (only when the caller can read the state member; else it is a plain action).</param>
    private static void WriteAction(Utf8JsonWriter w, ActionDescriptor a, TextSource text, bool transition)
    {
        w.WriteStartObject();
        w.WriteString("id", a.Id);
        w.WriteString("name", a.Name);
        w.WriteString("caption", text.Action(a));
        w.WriteString("selection", a.Selection switch { Selection.None => "none", Selection.Multiple => "multiple", _ => "single" });
        w.WriteString("kind", a.Kind switch { ActionKind.Popup => "popup", ActionKind.SingleChoice => "singleChoice", _ => "simple" });
        w.WriteString("requiredOperation", a.RequiredOperation == Operations.Read ? "read" : "write");
        if (text.Confirmation(a) is { } confirmation) w.WriteString("confirmation", confirmation);
        if (a.Category is { } category)
        {
            w.WriteString("category", category);
            w.WriteString("categoryCaption", text.Category(category));
        }
        if (a.Icon is { } icon) w.WriteString("icon", icon);
        w.WriteNumber("order", a.Order);
        if (a.Choices.Count > 0)
        {
            w.WriteStartArray("choices");
            foreach (var c in a.Choices)
            {
                w.WriteStartObject();
                w.WriteString("value", c.Value);
                w.WriteString("caption", text.Choice(a, c));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (a.Parameters is { } p) WriteParameters(w, p, text);
        if (transition && a.Transition is { } t)
        {
            w.WriteStartObject("transition");
            w.WriteString("machine", t.Machine.Id);
            w.WriteStartArray("from");
            foreach (var f in t.From) w.WriteStringValue(t.Machine.FindState(f)?.Name);
            w.WriteEndArray();
            w.WriteString("to", t.Machine.FindState(t.To)?.Name);
            w.WriteBoolean("requireReason", t.RequireReason);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    public static void WriteStateMachines(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e, EffectivePermissions permissions, TextSource text)
    {
        var p = permissions.For(e);
        var machines = registry.StateMachinesOf(e.Id).Where(m => p.CanReadMember(m.MemberIndex)).ToList();
        if (machines.Count == 0) return;
        w.WriteStartArray("stateMachines");
        foreach (var m in machines)
        {
            var member = e.Members[m.MemberIndex];
            w.WriteStartObject();
            w.WriteString("id", m.Id);
            w.WriteString("name", m.Name);
            w.WriteString("member", m.Member);
            w.WriteString("initial", m.FindState(m.Initial)?.Name);
            w.WriteStartArray("states");
            foreach (var s in m.States)
            {
                w.WriteStartObject();
                w.WriteString("value", s.Name);
                w.WriteNumber("number", s.Value);
                var enumValue = member.EnumValues.FirstOrDefault(v => v.Value == s.Value);
                w.WriteString("caption", enumValue is null ? s.Name : text.Enum(member.Id, enumValue));
                if (s.Color is { } color) w.WriteString("color", color);
                w.WriteBoolean("final", s.Final);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteParameters(Utf8JsonWriter w, EntityDescriptor p, TextSource text)
    {
        var defaults = p.Type is { } type ? ObjectJson.Snapshot(p, type.New()) : null;
        w.WriteStartObject("parameters");
        w.WriteString("id", p.Id);
        w.WriteString("caption", text.Entity(p));
        w.WriteStartArray("members");
        foreach (var m in p.Members.OrderBy(m => m.Order).ThenBy(m => m.Index))
        {
            w.WriteStartObject();
            w.WriteString("id", m.Id);
            w.WriteString("name", m.Name);
            w.WriteString("dataType", MetaWriter.DataTypeName(m.DataType));
            w.WriteString("caption", text.Member(m));
            w.WriteNumber("order", m.Order);
            w.WriteBoolean("required", m.IsRequired);
            w.WriteBoolean("nullable", m.IsNullable);
            if (m.MaxLength is { } max) w.WriteNumber("maxLength", max);
            if (m.Precision is { } precision) w.WriteNumber("precision", precision);
            if (m.Scale is { } scale) w.WriteNumber("scale", scale);
            if (m.RangeMin is { } rangeMin) w.WriteNumber("rangeMin", rangeMin);
            if (m.RangeMax is { } rangeMax) w.WriteNumber("rangeMax", rangeMax);
            if (m.Unit is { } unit) w.WriteString("unit", unit);
            if (m.Format is { } format) w.WriteString("format", format);
            WriteEnumValues(w, m.Id, m.EnumValues, text);
            if (m.EditorAlias is { } alias) w.WriteString("editorAlias", alias);
            w.WriteBoolean("canRead", true);
            w.WriteBoolean("canWrite", true);
            w.WriteBoolean("canCreate", true);
            if (defaults is not null)
            {
                w.WritePropertyName("default");
                TypedValueJson.Write(w, defaults[m.Index]);
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void WriteEnumValues(Utf8JsonWriter w, string memberId, IReadOnlyList<EnumValue> values, TextSource text)
    {
        if (values.Count == 0) return;
        w.WriteStartArray("enumValues");
        foreach (var v in values)
        {
            w.WriteStartObject();
            w.WriteString("name", v.Name);
            w.WriteNumber("value", v.Value);
            w.WriteString("caption", text.Enum(memberId, v));
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}
