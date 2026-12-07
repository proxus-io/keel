using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Views;

namespace Keel.AspNetCore.Meta;

/// <summary>
/// Writes the model trimmed for one role set (<c>GET /api/meta</c>). Only what the caller may use leaves the server:
/// entities the role set can read or create, members it can read/write/create, reference targets it can read, navigation
/// items it can navigate to and read. Views are merged first (code layers, then the tenant's database layers) and trimmed after the
/// merge, so no layer can add a member the role set may not see. Without database layers the output depends on (model, role set)
/// only and is cached per <see cref="EffectivePermissions"/>; with layers per (role set, layer versions). Its hash is the ETag.
/// <code>
/// { "roles":[..], "administrative":bool, "locale":"tr", "locales":["en","tr"], "timeZone"?:"Europe/Istanbul", "live"?:{"enabled":true}, "securityTools"?:{"viewAs":bool}, "branding"?:{"canEdit":true}, "settings"?:{"canEditTenant":bool}, "alarms"? (see MetaAlarmWriter), "ai"?:{"filter":true},
///   "navigation":[{"group":"Sales","caption":"Satış","items":[{"entityId":"Inventory.Customer","caption":"Müşteri"}]}],
///   "dashboards"? (see MetaDashboardWriter), "appActions"? (app actions the caller may run, see MetaLogicWriter),
///   "entities":[{ "id","name","module","caption","kind":"entity|telemetry","key","display","navigationGroup",
///      "time","orderBy","trendCharts"? (telemetry, see MetaTrendWriter), "hierarchy"?:{"parent","maxDepth"} (tree entities), "kanbans"? (see MetaKanbanWriter), "attachments"? (see MetaDashboardWriter), "operations":{"read","write","create","delete","navigate","history"? (audited only),"export","import","bulkEdit","bulkDelete"}, members carry "bulkEdit":true when a bulk edit may set them,
///      "members":[{ "id","name","dataType","caption","order","required","nullable","isKey","readOnly","hidden","sensitive"?,
///         "unit"?,"format"?,"currencyMember"?,"convertUnits"?,"maxLength","precision","scale","rangeMin","rangeMax","filterable","sortable","groupable","enumValues",
///         "reference","lookupPath","dataSource":{"dependsOn":[..]},"editorAlias","canRead","canWrite","canCreate" }],
///      "listView", "detailView", "lookupView", "views" (see MetaViewWriter), "collections", "relations" (see MetaRelationWriter), "series" (see MetaSeriesWriter), "actions", "stateMachines" (see MetaLogicWriter) }] }
/// </code>
/// </summary>
public static class MetaWriter
{
    public const string DefaultNavigationGroup = "Default";

    /// <summary>Writes the meta with the code-layer views of a freshly built <see cref="ViewRegistry"/> (tools and tests).</summary>
    public static void Write(Utf8JsonWriter w, ModelRegistry registry, EffectivePermissions permissions) =>
        Write(w, registry, ViewRegistry.Build(registry), permissions);

    /// <summary>Writes the meta in English (descriptor literals).</summary>
    public static void Write(Utf8JsonWriter w, ModelRegistry registry, IViewSource views, EffectivePermissions permissions) =>
        Write(w, registry, views, permissions, new MetaLocale(TextSource.Invariant, [TranslationCatalog.FallbackLocale], null));

    /// <summary>
    /// Writes the meta; <paramref name="views"/> gives the merged (untrimmed) views and appearance rules of an entity. Every caption is
    /// written through <see cref="MetaLocale.Text"/> after trimming, so a translation can never add a member or entity.
    /// </summary>
    public static void Write(Utf8JsonWriter w, ModelRegistry registry, IViewSource views, EffectivePermissions permissions, MetaLocale locale)
    {
        var text = locale.Text;
        var visible = registry.Entities.Where(e => permissions.For(e) is { } p && (p.CanRead || p.CanCreate)).ToList();
        w.WriteStartObject();
        w.WriteStartArray("roles");
        foreach (var role in permissions.Roles) w.WriteStringValue(role);
        w.WriteEndArray();
        w.WriteBoolean("administrative", permissions.IsAdministrative);
        w.WriteString("locale", text.Locale);
        w.WriteStartArray("locales");
        foreach (var l in locale.Locales) w.WriteStringValue(l);
        w.WriteEndArray();
        if (locale.TimeZone is { } tz) w.WriteString("timeZone", tz);
        if (locale.Time is { } time)
        {
            w.WriteString("timeZoneSource", time.ZoneSource);
            w.WriteString("formatLocale", time.FormatLocale);
            w.WriteString("formatLocaleSource", time.FormatLocaleSource);
            w.WriteString("weekStart", Keel.Runtime.Time.WeekStarts.Token(time.WeekStart));
            w.WriteString("tenantTimeZone", Keel.Runtime.Time.KeelTimeZones.IdOf(time.TenantZone));
        }
        if (locale.Live)
        {
            w.WriteStartObject("live");
            w.WriteBoolean("enabled", true);
            w.WriteEndObject();
        }
        if (locale.SecurityTools && permissions.IsAdministrative)
        {
            w.WriteStartObject("securityTools");
            w.WriteBoolean("viewAs", locale.ViewAs);
            w.WriteEndObject();
        }
        if (locale.Branding && permissions.CanEditBranding)
        {
            w.WriteStartObject("branding");
            w.WriteBoolean("canEdit", true);
            w.WriteEndObject();
        }
        if (locale.Users && permissions.CanAdminUsers)
        {
            w.WriteStartObject("users");
            w.WriteBoolean("canAdmin", true);
            w.WriteEndObject();
        }
        if (locale.Settings)
        {
            w.WriteStartObject("settings");
            w.WriteBoolean("canEditTenant", permissions.CanEditTenantSettings);
            w.WriteEndObject();
        }
        if (locale.Alarms) MetaAlarmWriter.Write(w, registry, permissions, text);
        if (locale.AiFilter)
        {
            w.WriteStartObject("ai");
            w.WriteBoolean("filter", true);
            w.WriteEndObject();
        }
        WriteNavigation(w, visible, permissions, text);
        MetaDashboardWriter.Write(w, registry, locale.Dashboards, permissions, text);
        MetaLogicWriter.WriteAppActions(w, registry, permissions, text);
        w.WriteStartArray("entities");
        foreach (var entity in visible) WriteEntity(w, registry, entity, views, permissions, text, locale);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void WriteNavigation(Utf8JsonWriter w, List<EntityDescriptor> visible, EffectivePermissions permissions, TextSource text)
    {
        var groups = visible
            .Where(e => e.NavigationGroup is not null && permissions.For(e) is { CanNavigate: true, CanRead: true }) // null: no entry
            .GroupBy(e => e.NavigationGroup!, StringComparer.Ordinal)
            .OrderBy(g => g.Key == DefaultNavigationGroup ? 0 : 1)
            .ThenBy(g => g.Key, StringComparer.Ordinal);
        w.WriteStartArray("navigation");
        foreach (var group in groups)
        {
            w.WriteStartObject();
            w.WriteString("group", group.Key);
            w.WriteString("caption", text.Nav(group.Key));
            w.WriteStartArray("items");
            foreach (var (e, caption) in group.Select(e => (e, text.Entity(e))).OrderBy(x => x.Item2, StringComparer.Ordinal).ThenBy(x => x.e.Id, StringComparer.Ordinal))
            {
                w.WriteStartObject();
                w.WriteString("entityId", e.Id);
                w.WriteString("caption", caption);
                w.WriteString("kind", Kind(e));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteEntity(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e,
        IViewSource views, EffectivePermissions permissions, TextSource text, MetaLocale locale)
    {
        var (import, bulk) = (locale.Import, locale.Bulk);
        var p = permissions.For(e);
        var members = e.Members.Where(m => Visible(p, m)).OrderBy(m => m.Order).ThenBy(m => m.Index).ToList();
        w.WriteStartObject();
        w.WriteString("id", e.Id);
        w.WriteString("name", e.Name);
        w.WriteString("module", e.Module);
        w.WriteString("caption", text.Entity(e));
        w.WriteString("kind", Kind(e));
        if (e.Key is { } key && p.CanReadMember(key.Index)) w.WriteString("key", key.Name); else w.WriteNull("key");
        if (p.CanReadMember(e.DisplayIndex)) w.WriteString("display", e.Display.Name); else w.WriteNull("display");
        w.WriteString("navigationGroup", e.NavigationGroup ?? DefaultNavigationGroup);
        Semantic.MetaSemanticWriter.WriteEntity(w, e);
        if (e.Kind == EntityKind.Telemetry)
        {
            if (p.CanReadMember(e.TimeIndex)) w.WriteString("time", e.Members[e.TimeIndex].Name); else w.WriteNull("time");
            w.WriteStartArray("orderBy");
            foreach (var i in e.OrderBy.Where(p.CanReadMember)) w.WriteStringValue(e.Members[i].Name);
            w.WriteEndArray();
            MetaTrendWriter.Write(w, e, p, text);
        }
        MetaKanbanWriter.Write(w, e, p, text);
        MetaDashboardWriter.WriteAttachments(w, e, permissions, locale);
        // Tree entities: only when the caller can read the parent member (the tree is derived from it).
        if (e.HierarchyParent is { } treeParent && p.CanReadMember(treeParent.Index))
        {
            w.WriteStartObject("hierarchy");
            w.WriteString("parent", treeParent.Name);
            w.WriteNumber("maxDepth", e.Hierarchy!.MaxDepth);
            w.WriteEndObject();
        }
        MetaBusinessZoneWriter.Write(w, registry, e, permissions);
        w.WriteStartObject("operations");
        w.WriteBoolean("read", p.CanRead);
        w.WriteBoolean("write", e.Kind == EntityKind.Entity && p.CanWrite);
        w.WriteBoolean("create", p.CanCreate);
        w.WriteBoolean("delete", e.Kind == EntityKind.Entity && p.CanDelete);
        w.WriteBoolean("navigate", p.CanNavigate && p.CanRead);
        if (permissions.Audit.IsAudited(e)) w.WriteBoolean("history", permissions.CanReadHistory(e));
        w.WriteBoolean("export", permissions.CanExport(e));
        w.WriteBoolean("import", import && Keel.Runtime.Import.ImportRules.CanImport(registry, permissions, e));
        var bulkEdit = bulk && Keel.Runtime.Bulk.BulkRules.CanBulkEdit(registry, permissions, e);
        w.WriteBoolean("bulkEdit", bulkEdit);
        w.WriteBoolean("bulkDelete", bulk && Keel.Runtime.Bulk.BulkRules.CanBulkDelete(registry, permissions, e));
        w.WriteEndObject();

        w.WriteStartArray("members");
        foreach (var m in members) WriteMember(w, registry, e, m, p, permissions, text, bulkEdit);
        MetaLogicWriter.WriteCalculatedMembers(w, e, p, text);
        w.WriteEndArray();

        MetaViewWriter.Write(w, registry, e, views.ViewsOf(e.Id), permissions, text);
        MetaViewWriter.WriteAppearance(w, e, views.AppearanceOf(e.Id), permissions);
        MetaLogicWriter.WriteCollections(w, registry, e, permissions, text);
        MetaRelationWriter.Write(w, registry, e, permissions, text);
        MetaSeriesWriter.Write(w, registry, e, permissions, text);
        MetaLogicWriter.WriteActions(w, registry, e, permissions, text);
        MetaLogicWriter.WriteStateMachines(w, registry, e, permissions, text);
        w.WriteEndObject();
    }

    internal static void WriteMember(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e, MemberDescriptor m,
        EntityPermissions p, EffectivePermissions permissions, TextSource text, bool bulkEdit = false)
    {
        var canRead = p.CanReadMember(m.Index);
        var editable = e.Kind == EntityKind.Entity && !m.ReadOnly && !m.IsKey;
        w.WriteStartObject();
        w.WriteString("id", m.Id);
        w.WriteString("name", m.Name);
        w.WriteString("dataType", DataTypeName(m.DataType));
        w.WriteString("caption", text.Member(m));
        w.WriteNumber("order", m.Order);
        w.WriteBoolean("required", m.IsRequired);
        w.WriteBoolean("nullable", m.IsNullable);
        if (m.IsKey) w.WriteBoolean("isKey", true);
        if (m.ReadOnly) w.WriteBoolean("readOnly", true);
        if (m.Hidden) w.WriteBoolean("hidden", true);
        if (m.Sensitive) w.WriteBoolean("sensitive", true);
        if (m.Unit is { } unit) w.WriteString("unit", unit);
        Semantic.MetaSemanticWriter.WriteMember(w, m, canRead);
        if (m.Format is { } format) w.WriteString("format", format);
        if (m.CurrencyMember is { } currency) w.WriteString("currencyMember", currency);
        if (m.ConvertUnits) w.WriteBoolean("convertUnits", true);
        if (m.MaxLength is { } max) w.WriteNumber("maxLength", max);
        if (m.Precision is { } precision) w.WriteNumber("precision", precision);
        if (m.Scale is { } scale) w.WriteNumber("scale", scale);
        if (m.RangeMin is { } rangeMin) w.WriteNumber("rangeMin", rangeMin);
        if (m.RangeMax is { } rangeMax) w.WriteNumber("rangeMax", rangeMax);
        w.WriteBoolean("filterable", canRead && m.Filterable);
        w.WriteBoolean("sortable", canRead && m.Sortable);
        w.WriteBoolean("groupable", canRead && m.Groupable);
        if (m.EnumValues.Count > 0)
        {
            w.WriteStartArray("enumValues");
            foreach (var v in m.EnumValues)
            {
                w.WriteStartObject();
                w.WriteString("name", v.Name);
                w.WriteNumber("value", v.Value);
                w.WriteString("caption", text.Enum(m.Id, v));
                Semantic.MetaSemanticWriter.WriteEnumValue(w, v, canRead);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (m.ReferenceEntityId is { } target && permissions.For(target).CanRead)
        {
            w.WriteString("reference", target);
            if (LookupPath(registry, m, permissions) is { } path) w.WriteString("lookupPath", path);
            if (m.DataSourceCriteria is not null)
            {
                // Candidates come from POST data/{entity}/candidates/{member}; a change of a dependsOn member may invalidate the value.
                w.WriteStartObject("dataSource");
                w.WriteStartArray("dependsOn");
                foreach (var parameter in m.DataSourceParameters) w.WriteStringValue(parameter);
                w.WriteEndArray();
                w.WriteEndObject();
            }
        }
        if (m.EditorAlias is { } alias) w.WriteString("editorAlias", alias);
        if (m.TimeZone) w.WriteBoolean("timeZone", true);
        if (m.WorkCalendar) w.WriteBoolean("workCalendar", true);
        if (m.File is { } file)
        {
            // maxBytes only when declared: 0 = the host's Keel:Files:MaxBytes (enforced by the upload endpoint either way).
            w.WriteStartObject("file");
            if (file.MaxBytes > 0) w.WriteNumber("maxBytes", file.MaxBytes);
            w.WriteStartArray("accept");
            foreach (var a in file.Accept) w.WriteStringValue(a);
            w.WriteEndArray();
            w.WriteBoolean("image", file.Image);
            w.WriteEndObject();
        }
        if (canRead && registry.StateMachineOf(e.Id, m.Index) is { } machine) w.WriteString("stateMachine", machine.Id);
        if (m.AutoNumber is { } auto)
        {
            // Assigned by the server (never writable: canWrite / canCreate are false); the UI shows "(auto)" while it is empty.
            w.WriteStartObject("autoNumber");
            if (auto.Pattern is { } pattern) w.WriteString("pattern", pattern);
            w.WriteString("when", auto.When == AutoNumberWhen.OnTransition ? "onTransition" : "onCreate");
            if (auto.Transition is { } transition) w.WriteString("transition", transition);
            w.WriteEndObject();
        }
        w.WriteBoolean("canRead", canRead);
        w.WriteBoolean("canWrite", editable && p.CanWriteMember(m.Index));
        w.WriteBoolean("canCreate", (editable || (m.IsKey && e.Kind == EntityKind.Entity)) && p.CanCreateMember(m.Index));
        if (bulkEdit && Keel.Runtime.Bulk.BulkRules.CanEditMember(registry, p, m)) w.WriteBoolean("bulkEdit", true);
        w.WriteEndObject();
    }

    private static bool Visible(EntityPermissions p, MemberDescriptor m) =>
        p.CanReadMember(m.Index) || p.CanWriteMember(m.Index) || p.CanCreateMember(m.Index);

    private static string? LookupPath(ModelRegistry registry, MemberDescriptor m, EffectivePermissions permissions) =>
        ViewTrimmer.LookupPath(registry, m, permissions);

    private static string Kind(EntityDescriptor e) => e.Kind == EntityKind.Entity ? "entity" : "telemetry";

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
}

/// <summary>The locale of a meta document: its texts, the supported locales (for the UI's switcher) and the user's time zone hint.</summary>
public sealed record MetaLocale(TextSource Text, IReadOnlyList<string> Locales, string? TimeZone)
{
    /// <summary>The caller's resolved viewer zone, formatting locale and week start (<c>timeZoneSource</c>, <c>formatLocale</c>,
    /// <c>formatLocaleSource</c>, <c>weekStart</c>); null = not written.</summary>
    public Keel.Runtime.Time.ResolvedTime? Time { get; init; }

    /// <summary>Is <c>GET /api/events</c> served (<c>"live":{"enabled":true}</c>)?</summary>
    public bool Live { get; init; }

    /// <summary>Is CSV/XLSX import enabled (<c>Keel:Import:Enabled</c>; <c>operations.import</c> is false otherwise)?</summary>
    public bool Import { get; init; } = true;

    /// <summary>Is bulk edit / delete enabled (<c>Keel:Bulk:Enabled</c>; <c>operations.bulkEdit</c> / <c>bulkDelete</c> are false otherwise)?</summary>
    public bool Bulk { get; init; } = true;

    /// <summary>Are the security tools enabled (<c>"securityTools":{"viewAs":bool}</c>, written for administrative role sets only)?</summary>
    public bool SecurityTools { get; init; }

    /// <summary>Is view-as configured (<c>Keel:Security:ViewAsKey</c>)?</summary>
    public bool ViewAs { get; init; }

    /// <summary>Is tenant branding served (<c>"branding":{"canEdit":true}</c>, written for role sets that may change it)?</summary>
    public bool Branding { get; init; }

    /// <summary>Is the user directory served (<c>"users":{"canAdmin":true}</c>, written for role sets that may administer users)?</summary>
    public bool Users { get; init; }

    /// <summary>Is the alarm API served (<c>"alarms"</c>, see <see cref="MetaAlarmWriter"/>)?</summary>
    public bool Alarms { get; init; }

    /// <summary>Are natural-language filters served (<c>"ai":{"filter":true}</c>, <c>Keel:Ai</c> active)?</summary>
    public bool AiFilter { get; init; }

    /// <summary>Are layered settings served (<c>"settings":{"canEditTenant":bool}</c>, written for every caller)?</summary>
    public bool Settings { get; init; }

    /// <summary>Validated dashboards (<c>"dashboards"</c>, trimmed per caller); empty = none.</summary>
    public IReadOnlyList<Keel.Runtime.Views.DashboardDefinition> Dashboards { get; init; } = [];

    /// <summary>Attachment options (<c>"attachments"</c> of <c>[Attachments]</c> entities); null = not written.</summary>
    public Files.KeelAttachmentOptions? Attachments { get; init; }

    /// <summary><c>Keel:Files:HardMaxBytes</c>, the cap of every attachment size.</summary>
    public long FilesHardMaxBytes { get; init; } = long.MaxValue;
}
