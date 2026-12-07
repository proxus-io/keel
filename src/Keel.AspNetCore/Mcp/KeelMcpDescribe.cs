using System.Text.Json;
using Keel.AspNetCore.Meta;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Security;

namespace Keel.AspNetCore.Mcp;

/// <summary>
/// <c>keel_describe</c> / <c>keel://model</c>: a compact model description trimmed exactly like <c>/api/meta</c> — entities the caller can
/// read or create, members it can read / write / create, reference targets it can read, actions it may run, state machines whose state
/// member it can read — with captions in the caller's locale. Without an entity: the index (entities, operations, actions); with one: its
/// members, calculated members, collections, relations, actions, state machines and kanbans (the latter four written by the <c>/api/meta</c> writers).
/// </summary>
internal static class KeelMcpDescribe
{
    /// <summary>Entities in the description (the <c>/api/meta</c> rule: readable or creatable).</summary>
    public static bool Visible(EffectivePermissions permissions, EntityDescriptor e) => permissions.For(e) is { } p && (p.CanRead || p.CanCreate);

    public static void WriteIndex(Utf8JsonWriter w, ModelRegistry registry, EffectivePermissions permissions, TextSource text,
        Keel.Runtime.Query.CriteriaContext? context = null)
    {
        w.WriteStartObject();
        w.WriteString("locale", text.Locale);
        if (context is not null)
        {
            // Relative dates (today, inPeriod) and local buckets are resolved in this zone and week.
            w.WriteString("timeZone", context.Time.ZoneId);
            w.WriteString("today", context.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            w.WriteString("weekStart", Keel.Runtime.Time.WeekStarts.Token(context.Time.WeekStart));
        }
        w.WriteStartArray("entities");
        foreach (var e in registry.Entities.Where(e => Visible(permissions, e)))
        {
            var p = permissions.For(e);
            w.WriteStartObject();
            w.WriteString("id", e.Id);
            w.WriteString("caption", text.Entity(e));
            w.WriteString("kind", e.Kind == EntityKind.Entity ? "entity" : "telemetry");
            WriteOperations(w, e, p);
            var actions = Actions(registry, permissions, e).ToList();
            if (actions.Count > 0)
            {
                w.WriteStartArray("actions");
                foreach (var a in actions) w.WriteStringValue(a.Id);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteString("hint", "Call keel_describe with an entity id for its members, actions and state machines. Named object sets " +
            "(saved entity + criteria + traversal): keel_object_sets, then keel_object_set or {\"inSet\":\"<name>\"} in a filter.");
        w.WriteEndObject();
    }

    public static void WriteEntity(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e, EffectivePermissions permissions, TextSource text)
    {
        var p = permissions.For(e);
        w.WriteStartObject();
        w.WriteString("id", e.Id);
        w.WriteString("caption", text.Entity(e));
        w.WriteString("kind", e.Kind == EntityKind.Entity ? "entity" : "telemetry");
        if (e.Key is { } key && p.CanReadMember(key.Index)) w.WriteString("key", key.Name);
        if (p.CanReadMember(e.DisplayIndex)) w.WriteString("display", e.Display.Name);
        if (e.Kind == EntityKind.Telemetry && p.CanReadMember(e.TimeIndex)) w.WriteString("time", e.Members[e.TimeIndex].Name);
        WriteOperations(w, e, p);
        Meta.MetaBusinessZoneWriter.Write(w, registry, e, permissions); // relative periods resolve per row in the site zone (keel_calendar)
        w.WriteStartArray("members");
        foreach (var m in e.Members.Where(m => p.CanReadMember(m.Index) || p.CanWriteMember(m.Index) || p.CanCreateMember(m.Index))
                     .OrderBy(m => m.Order).ThenBy(m => m.Index))
            WriteMember(w, registry, e, m, p, permissions, text);
        foreach (var c in e.Calculated.Where(p.CanReadCalculated).OrderBy(c => c.Order))
        {
            w.WriteStartObject();
            w.WriteString("name", c.Name);
            w.WriteString("type", MetaWriter.DataTypeName(c.DataType));
            w.WriteString("caption", text.Calculated(c));
            w.WriteBoolean("calculated", true);
            WriteEnum(w, c.Id, c.EnumValues, text);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        MetaLogicWriter.WriteCollections(w, registry, e, permissions, text);
        MetaRelationWriter.Write(w, registry, e, permissions, text);
        MetaSeriesWriter.Write(w, registry, e, permissions, text);
        MetaLogicWriter.WriteActions(w, registry, e, permissions, text);
        MetaLogicWriter.WriteStateMachines(w, registry, e, permissions, text);
        MetaKanbanWriter.Write(w, e, p, text);
        w.WriteEndObject();
    }

    /// <summary>Actions the caller may run on <paramref name="e"/> (the <c>POST /api/actions</c> rule: readable entity and CanExecute).</summary>
    public static IEnumerable<ActionDescriptor> Actions(ModelRegistry registry, EffectivePermissions permissions, EntityDescriptor e) =>
        e.Kind == EntityKind.Entity && permissions.For(e).CanRead ? registry.ActionsOf(e.Id).Where(permissions.CanExecute) : [];

    private static void WriteOperations(Utf8JsonWriter w, EntityDescriptor e, EntityPermissions p)
    {
        w.WriteStartArray("operations");
        if (p.CanRead) w.WriteStringValue("read");
        if (p.CanCreate) w.WriteStringValue("create");
        if (e.Kind == EntityKind.Entity && p.CanWrite) w.WriteStringValue("update");
        if (e.Kind == EntityKind.Entity && p.CanDelete) w.WriteStringValue("delete");
        w.WriteEndArray();
    }

    private static void WriteMember(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e, MemberDescriptor m, EntityPermissions p,
        EffectivePermissions permissions, TextSource text)
    {
        var canRead = p.CanReadMember(m.Index);
        var editable = e.Kind == EntityKind.Entity && !m.ReadOnly && !m.IsKey;
        w.WriteStartObject();
        w.WriteString("name", m.Name);
        w.WriteString("type", MetaWriter.DataTypeName(m.DataType));
        w.WriteString("caption", text.Member(m));
        if (m.IsKey) w.WriteBoolean("key", true);
        if (m.IsRequired) w.WriteBoolean("required", true);
        if (!canRead) w.WriteBoolean("canRead", false);
        if (editable && p.CanWriteMember(m.Index)) w.WriteBoolean("canWrite", true);
        if ((editable || (m.IsKey && e.Kind == EntityKind.Entity)) && p.CanCreateMember(m.Index)) w.WriteBoolean("canCreate", true);
        if (canRead && m.Filterable) w.WriteBoolean("filterable", true);
        if (canRead && m.Sortable) w.WriteBoolean("sortable", true);
        if (canRead && m.Groupable) w.WriteBoolean("groupable", true);
        if (m.Sensitive) w.WriteBoolean("sensitive", true);
        if (m.Unit is { } unit) w.WriteString("unit", unit);
        if (m.MaxLength is { } max) w.WriteNumber("maxLength", max);
        if (m.Scale is { } scale) w.WriteNumber("scale", scale);
        if (m.RangeMin is { } min) w.WriteNumber("min", min);
        if (m.RangeMax is { } rangeMax) w.WriteNumber("max", rangeMax);
        WriteEnum(w, m.Id, m.EnumValues, text);
        if (m.ReferenceEntityId is { } target && permissions.For(target).CanRead) w.WriteString("reference", target);
        if (m.AutoNumber is not null) w.WriteBoolean("autoNumber", true);
        if (canRead && registry.StateMachineOf(e.Id, m.Index) is { } machine) w.WriteString("stateMachine", machine.Id);
        w.WriteEndObject();
    }

    private static void WriteEnum(Utf8JsonWriter w, string memberId, IReadOnlyList<EnumValue> values, TextSource text)
    {
        if (values.Count == 0) return;
        w.WriteStartArray("enum");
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
