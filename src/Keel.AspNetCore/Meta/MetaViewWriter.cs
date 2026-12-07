using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Security;
using Keel.Runtime.Views;
using Keel.Views;

namespace Keel.AspNetCore.Meta;

/// <summary>
/// Writes an entity's views, merged and then trimmed for the caller (<see cref="ViewTrimmer"/> — meta never contains a member the
/// caller may not see, whatever a layer placed):
/// <code>
/// "listView":{"id","columns":[path..],"hiddenColumns"?:[path],"widths"?:{path:px},"captions"?:{path:text},"summaries"?:{path:fn},
///             "sort"?:[{"field","desc"?}],"groupBy"?:path,"caption"?},
/// "detailView":{"id","items":[memberId..] (flattened from the layout),"layout":Node,"caption"?},
/// "lookupView":{"id","columns":[path..]},
/// "views"?:[{"id","kind":"list|detail","name","caption"?, ...the list/detail shape}]   (named views)
/// Node = {"type":"root|group|tabs|tab|item|collection|space","id","caption"?,"showCaption"?:false,"columns"?,"span"?,
///         "member"?:memberId,"collection"?:collectionId,"display"?,"editorAlias"?,"readOnly"?:true,"children"?:[Node]}
/// </code>
/// </summary>
internal static class MetaViewWriter
{
    public static void Write(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e, IReadOnlyList<ViewDefinition> views,
        EffectivePermissions permissions, TextSource text)
    {
        ViewDefinition Default(ViewKind kind) => views.FirstOrDefault(v => v.Kind == kind && v.Name is null) ?? kind switch
        {
            ViewKind.Detail => DefaultViewBuilder.Detail(e),
            ViewKind.List => DefaultViewBuilder.List(e),
            _ => DefaultViewBuilder.Lookup(e),
        };
        ViewDefinition Trim(ViewDefinition v) => ViewTrimmer.Trim(registry, e, v, permissions);

        w.WritePropertyName("listView");
        WriteList(w, registry, e, Trim(Default(ViewKind.List)), permissions, named: false, text);
        w.WritePropertyName("detailView");
        WriteDetail(w, e, Trim(Default(ViewKind.Detail)), named: false, text);
        var lookup = Trim(Default(ViewKind.Lookup));
        w.WriteStartObject("lookupView");
        w.WriteString("id", lookup.Id);
        WriteColumns(w, registry, e, lookup, permissions);
        w.WriteEndObject();

        var named = views.Where(v => v.Name is not null && v.Kind != ViewKind.Lookup).ToList();
        if (named.Count == 0) return;
        w.WriteStartArray("views");
        foreach (var v in named)
        {
            if (v.Kind == ViewKind.List) WriteList(w, registry, e, Trim(v), permissions, named: true, text);
            else WriteDetail(w, e, Trim(v), named: true, text);
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// <c>"appearance":[{"id","criteria"?,"targets":[..],"context":"any|list|detail","priority","visible"?,"enabled"?,"backColor"?,
    /// "fontColor"?,"bold"?,"italic"?,"strike"?}]</c>, trimmed (<see cref="AppearanceRules.Trim"/>); omitted when empty. The criteria is
    /// re-written canonically from the parsed tree.
    /// </summary>
    public static void WriteAppearance(Utf8JsonWriter w, EntityDescriptor e, IReadOnlyList<AppearanceRule> rules, EffectivePermissions permissions)
    {
        if (rules.Count == 0) return;
        var trimmed = AppearanceRules.Trim(e, rules, permissions);
        if (trimmed.Count == 0) return;
        w.WriteStartArray("appearance");
        foreach (var (rule, targets) in trimmed)
        {
            var a = rule.Descriptor;
            w.WriteStartObject();
            w.WriteString("id", a.Id);
            if (rule.Criteria is { } criteria)
            {
                w.WritePropertyName("criteria");
                Keel.Runtime.Json.CriteriaJson.Write(w, criteria);
            }
            w.WriteStartArray("targets");
            foreach (var t in targets) w.WriteStringValue(t);
            w.WriteEndArray();
            w.WriteString("context", a.Context switch { Keel.AppearanceContext.ListView => "list", Keel.AppearanceContext.DetailView => "detail", _ => "any" });
            w.WriteNumber("priority", a.Priority);
            if (a.Visible is { } visible) w.WriteBoolean("visible", visible);
            if (a.Enabled is { } enabled) w.WriteBoolean("enabled", enabled);
            if (a.BackColor is not null) w.WriteString("backColor", a.BackColor);
            if (a.FontColor is not null) w.WriteString("fontColor", a.FontColor);
            if (a.Bold is { } bold) w.WriteBoolean("bold", bold);
            if (a.Italic is { } italic) w.WriteBoolean("italic", italic);
            if (a.Strikethrough is { } strike) w.WriteBoolean("strike", strike);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteHeader(Utf8JsonWriter w, ViewDefinition v, bool named, TextSource text)
    {
        w.WriteStartObject();
        w.WriteString("id", v.Id);
        if (named)
        {
            w.WriteString("kind", v.Kind == ViewKind.List ? "list" : "detail");
            w.WriteString("name", v.Name);
        }
        if (ViewCaption(text, v) is { } caption) w.WriteString("caption", caption);
    }

    /// <summary>Per-locale layer captions pick the caller's locale; other layer captions stay literal; the rest use <c>view:{viewId}</c>
    /// when translated.</summary>
    internal static string? ViewCaption(TextSource text, ViewDefinition v) =>
        v.Captions is not null ? Keel.Runtime.Views.LayerCaptions.Resolve(v.Captions, text.Locale, v.Caption)
        : v.Caption is not null && v.CaptionSource == CaptionSource.Layer ? v.Caption : text.Find(TextSource.Keys.View(v.Id)) ?? v.Caption;

    /// <summary>
    /// A node's caption in the caller's locale: per-locale layer captions (<see cref="LayoutNode.Captions"/>) pick the caller's locale
    /// (exact tag, language, then <c>en</c> / first); a database layer's plain caption is literal (never translated); otherwise
    /// <c>layout:{viewId}/{nodeId}</c> wins, then model-derived captions (collection tabs, the history tab) are translated through
    /// their model keys, else the literal. Null = the client shows the member's (already translated) caption.
    /// </summary>
    internal static string? NodeCaption(TextSource text, EntityDescriptor e, string viewId, LayoutNode n)
    {
        if (n.Captions is not null) return Keel.Runtime.Views.LayerCaptions.Resolve(n.Captions, text.Locale, n.Caption);
        if (n.Caption is not null && n.CaptionSource == CaptionSource.Layer) return n.Caption;
        if (text.Find(TextSource.Keys.Layout(viewId, n.Id)) is { } translated) return translated;
        if (n.Caption is null || n.CaptionSource != CaptionSource.Default) return n.Caption;
        if (n.Id == ViewIds.HistoryTab) return text.Message(MessageCodes.HistoryTab, n.Caption);
        if (n.Id == ViewIds.TrendsTab) return text.Message(MessageCodes.TrendsTab, n.Caption);
        if (n.Id == ViewIds.AttachmentsTab) return text.Message(MessageCodes.AttachmentsTab, n.Caption);
        if (n.Id == ViewIds.AlarmsTab) return text.Message(AlarmMessageCodes.Tab, n.Caption);
        if (n.Id == ViewIds.RelationsTab) return text.Message(GraphMessageCodes.Tab, n.Caption);
        if (n.Id == ViewIds.SeriesTab) return text.Message(SeriesMessageCodes.Tab, n.Caption);
        if (n.Type == LayoutNodeType.Tab && n.Children is [{ Type: LayoutNodeType.Collection } c] && e.FindCollection(c.Id) is { } collection
            && n.Caption == collection.Caption)
            return text.Collection(collection);
        return n.Caption;
    }

    private static void WriteList(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e, ViewDefinition v, EffectivePermissions permissions,
        bool named, TextSource text)
    {
        WriteHeader(w, v, named, text);
        var columns = WriteColumns(w, registry, e, v, permissions);
        var hidden = columns.Where(c => !c.Node.Visible).ToList();
        if (hidden.Count > 0)
        {
            w.WriteStartArray("hiddenColumns");
            foreach (var c in hidden) w.WriteStringValue(c.Field);
            w.WriteEndArray();
        }
        if (columns.Any(c => c.Node.Width is not null))
        {
            w.WriteStartObject("widths");
            foreach (var c in columns.Where(c => c.Node.Width is not null)) w.WriteNumber(c.Field, c.Node.Width!.Value);
            w.WriteEndObject();
        }
        if (columns.Any(c => c.Node.Summary is not null))
        {
            // Footer totals by column path (count/sum/min/max/avg); the client queries them, re-checked against the caller's permissions.
            w.WriteStartObject("summaries");
            foreach (var c in columns.Where(c => c.Node.Summary is not null)) w.WriteString(c.Field, ViewRules.SummaryName(c.Node.Summary!.Value));
            w.WriteEndObject();
        }
        var captions = columns.Select(c => (c.Field, Caption: NodeCaption(text, e, v.Id, c.Node))).Where(c => c.Caption is not null).ToList();
        if (captions.Count > 0)
        {
            w.WriteStartObject("captions");
            foreach (var (field, caption) in captions) w.WriteString(field, caption);
            w.WriteEndObject();
        }
        string Field(string member) => ViewTrimmer.ColumnField(registry, e.FindMember(member)!, permissions);
        if (v.Sort.Count > 0)
        {
            w.WriteStartArray("sort");
            foreach (var s in v.Sort)
            {
                w.WriteStartObject();
                w.WriteString("field", Field(s.Member));
                if (s.Descending) w.WriteBoolean("desc", true);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (v.GroupBy is { } g) w.WriteString("groupBy", Field(g));
        w.WriteEndObject();
    }

    private static List<(LayoutNode Node, string Field)> WriteColumns(Utf8JsonWriter w, ModelRegistry registry, EntityDescriptor e,
        ViewDefinition v, EffectivePermissions permissions)
    {
        var columns = v.Root.Children.Where(c => c.Type == LayoutNodeType.Column)
            .Select(c => (Node: c, Field: e.FindMember(c.Id) is { } m ? ViewTrimmer.ColumnField(registry, m, permissions) : c.Id)).ToList();
        w.WriteStartArray("columns");
        foreach (var c in columns) w.WriteStringValue(c.Field);
        w.WriteEndArray();
        return columns;
    }

    private static void WriteDetail(Utf8JsonWriter w, EntityDescriptor e, ViewDefinition v, bool named, TextSource text)
    {
        WriteHeader(w, v, named, text);
        w.WriteStartArray("items");
        foreach (var id in ViewTrimmer.ItemIds(e, v.Root)) w.WriteStringValue(id);
        w.WriteEndArray();
        w.WritePropertyName("layout");
        WriteNode(w, e, v.Id, v.Root, text);
        w.WriteEndObject();
    }

    private static void WriteNode(Utf8JsonWriter w, EntityDescriptor e, string viewId, LayoutNode n, TextSource text)
    {
        w.WriteStartObject();
        w.WriteString("type", ViewRules.TypeName(n.Type));
        w.WriteString("id", n.Id);
        if (n.Type != LayoutNodeType.Root && NodeCaption(text, e, viewId, n) is { } caption) w.WriteString("caption", caption);
        if (!n.ShowCaption && n.Type is LayoutNodeType.Group or LayoutNodeType.Tab) w.WriteBoolean("showCaption", false);
        if (n.IsContainer && n.Type != LayoutNodeType.Tabs) w.WriteNumber("columns", n.Columns);
        if (n.Span != 1) w.WriteNumber("span", n.Span);
        switch (n.Type)
        {
            case LayoutNodeType.Item:
                w.WriteString("member", e.FindMember(n.Id)?.Id ?? e.FindCalculated(n.Id)!.Id);
                if (n.EditorAlias is not null) w.WriteString("editorAlias", n.EditorAlias);
                if (n.ReadOnly) w.WriteBoolean("readOnly", true);
                break;
            case LayoutNodeType.Collection:
                w.WriteString("collection", e.FindCollection(n.Id)!.Id);
                w.WriteString("display", n.Display ?? ViewRules.ListDisplay);
                break;
            case LayoutNodeType.Panel:
                w.WriteString("panel", ViewIds.PanelName(n.Id));
                break;
        }
        if (n.Children.Count > 0)
        {
            w.WriteStartArray("children");
            foreach (var c in n.Children) WriteNode(w, e, viewId, c, text);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }
}
