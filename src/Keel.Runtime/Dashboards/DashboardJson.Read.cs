using System.Text.Json;
using Keel.Runtime.Json;

namespace Keel.Runtime.Dashboards;

/// <summary>
/// Reflection-free reader and writer of <see cref="DashboardDocument"/> (<c>keel.dashboard/v1</c>). Strict: unknown or duplicate
/// properties, wrong types and unknown enum values raise <see cref="CriteriaFormatException"/> naming the JSONPath-like location; widget
/// <c>options</c> (any JSON object ≤ 16 KB) and criteria are kept as canonical raw JSON, so a document round-trips losslessly, including
/// the options of custom widget types. Limits and cross-references are checked by <see cref="DashboardRules.Check"/> after parsing.
/// </summary>
public static partial class DashboardJson
{
    /// <summary>Parses a whole document (nothing may follow it).</summary>
    public static DashboardDocument Parse(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > DashboardRules.MaxDocumentBytes * 2) throw Bad($"The document exceeds {DashboardRules.MaxDocumentBytes} bytes.", "$");
        var source = new Source(utf8.ToArray());
        var r = new Utf8JsonReader(source.Bytes, ReaderOptions);
        JsonReading.Start(ref r);
        var doc = ReadDocument(ref r, "$", source);
        JsonReading.End(ref r);
        return doc;
    }

    public static DashboardDocument Parse(string json) => Parse(System.Text.Encoding.UTF8.GetBytes(json));

    private static DashboardDocument ReadDocument(ref Utf8JsonReader r, string path, Source source)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? schema = null, folder = null, context = null;
        LocalText? title = null, description = null;
        List<string>? tags = null;
        DashboardTime? time = null;
        List<DashboardVariable>? variables = null;
        List<KeyValuePair<string, DashboardWidget>>? elements = null;
        List<DashboardSection>? sections = null;
        List<DashboardLink>? links = null;
        DashboardKiosk? kiosk = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "schema": schema = Str(ref r, p); break;
                case "title": title = Local(ref r, p); break;
                case "description": description = Local(ref r, p); break;
                case "tags": tags = StrList(ref r, p, DashboardRules.MaxTags); break;
                case "folder": folder = Str(ref r, p); break;
                case "time": time = ReadTime(ref r, p); break;
                case "variables": variables = ReadVariables(ref r, p, source); break;
                case "elements": elements = ReadElements(ref r, p, source); break;
                case "layout": sections = ReadLayout(ref r, p); break;
                case "context": context = ReadContext(ref r, p); break;
                case "links": links = ReadLinks(ref r, p); break;
                case "kiosk": kiosk = ReadKiosk(ref r, p); break;
                default: throw Unknown(name, path);
            }
        }
        if (schema != DashboardDocument.Schema) throw Bad($"'schema' must be \"{DashboardDocument.Schema}\".", path + ".schema");
        return new DashboardDocument
        {
            Title = title ?? throw Bad("'title' is required.", path),
            Description = description,
            Tags = tags,
            Folder = folder,
            Time = time ?? throw Bad("'time' is required.", path),
            Variables = variables,
            Elements = elements ?? throw Bad("'elements' is required.", path),
            Sections = sections ?? throw Bad("'layout' is required.", path),
            ContextEntity = context,
            Links = links,
            Kiosk = kiosk,
        };
    }

    private static DashboardTime ReadTime(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? from = null, to = null, zone = null;
        int? refresh = null;
        List<string>? quick = null;
        bool? editable = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "from": from = Str(ref r, p); break;
                case "to": to = Str(ref r, p); break;
                case "zone": zone = Str(ref r, p); break;
                case "refresh": refresh = Int(ref r, p); break;
                case "quickRanges": quick = StrList(ref r, p, DashboardRules.MaxQuickRanges); break;
                case "editable": editable = Bool(ref r, p); break;
                default: throw Unknown(name, path);
            }
        }
        return new DashboardTime
        {
            From = from ?? throw Bad("'from' is required.", path), To = to, Zone = zone, Refresh = refresh, QuickRanges = quick, Editable = editable,
        };
    }

    private static WidgetTime ReadWidgetTime(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? from = null, to = null, zone = null;
        bool? hide = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "from": from = Str(ref r, p); break;
                case "to": to = Str(ref r, p); break;
                case "zone": zone = Str(ref r, p); break;
                case "hideTime": hide = Bool(ref r, p); break;
                default: throw Unknown(name, path);
            }
        }
        return new WidgetTime(from ?? throw Bad("'from' is required.", path), to, zone, hide);
    }

    private static List<DashboardVariable> ReadVariables(ref Utf8JsonReader r, string path, Source source)
    {
        var list = new List<DashboardVariable>();
        var index = -1;
        while (NextItem(ref r, path, ref index, DashboardRules.MaxVariables, out var item)) list.Add(ReadVariable(ref r, item, source));
        return list;
    }

    private static DashboardVariable ReadVariable(ref Utf8JsonReader r, string path, Source source)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? kind = null, name = null, entity = null, filter = null, parent = null, parentMember = null, token = null, text = null;
        LocalText? label = null;
        bool? hidden = null, multi = null, includeAll = null;
        List<string>? defaults = null;
        List<ChoiceOption>? options = null;
        while (NextProperty(ref r, path, seen, out var prop, out var p))
        {
            switch (prop)
            {
                case "kind": kind = Str(ref r, p); break;
                case "name": name = Str(ref r, p); break;
                case "label": label = Local(ref r, p); break;
                case "hidden": hidden = Bool(ref r, p); break;
                case "entity": entity = Str(ref r, p); break;
                case "filter": filter = Raw(ref r, p, source, DashboardRules.MaxCriteriaBytes); break;
                case "parent": parent = Str(ref r, p); break;
                case "parentMember": parentMember = Str(ref r, p); break;
                case "multi": multi = Bool(ref r, p); break;
                case "includeAll": includeAll = Bool(ref r, p); break;
                case "options": options = ReadChoices(ref r, p); break;
                case "default":
                    if (r.TokenType == JsonTokenType.String) token = text = Str(ref r, p);
                    else defaults = StrList(ref r, p, DashboardRules.MaxIds);
                    break;
                default: throw Unknown(prop, path);
            }
        }
        if (name is null) throw Bad("'name' is required.", path);
        void Only(params string[] allowed)
        {
            foreach (var s in seen)
                if (Array.IndexOf(allowed, s) < 0 && s is not ("kind" or "name" or "label" or "hidden" or "default"))
                    throw Unknown(s, path);
        }
        switch (kind)
        {
            case "object":
                Only("entity", "filter", "parent", "parentMember", "multi", "includeAll");
                if (token is not null && token is not ("all" or "first")) throw Bad("'default' must be ids, \"all\" or \"first\".", path + ".default");
                return new ObjectVariable
                {
                    Name = name, Label = label, Hidden = hidden, Entity = entity ?? throw Bad("'entity' is required.", path), Filter = filter,
                    Parent = parent, ParentMember = parentMember, Multi = multi, IncludeAll = includeAll, Default = defaults, DefaultToken = token,
                };
            case "choice":
                Only("options", "multi");
                if (token is not null) throw Bad("'default' must be an array of values.", path + ".default");
                return new ChoiceVariable
                {
                    Name = name, Label = label, Hidden = hidden, Options = options ?? throw Bad("'options' is required.", path), Multi = multi, Default = defaults,
                };
            case "text":
                Only();
                if (defaults is not null) throw Bad("'default' must be a string.", path + ".default");
                return new TextVariable { Name = name, Label = label, Hidden = hidden, Default = text };
            default:
                throw Bad("'kind' must be object, choice or text.", path + ".kind");
        }
    }

    private static List<ChoiceOption> ReadChoices(ref Utf8JsonReader r, string path)
    {
        var list = new List<ChoiceOption>();
        var index = -1;
        while (NextItem(ref r, path, ref index, DashboardRules.MaxChoices, out var item))
        {
            StartObject(ref r, item);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? value = null;
            LocalText? label = null;
            while (NextProperty(ref r, item, seen, out var name, out var p))
            {
                switch (name)
                {
                    case "value": value = Str(ref r, p); break;
                    case "label": label = Local(ref r, p); break;
                    default: throw Unknown(name, item);
                }
            }
            list.Add(new ChoiceOption(value ?? throw Bad("'value' is required.", item), label));
        }
        return list;
    }

    private static List<DashboardSection> ReadLayout(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? kind = null;
        List<DashboardSection>? sections = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "kind": kind = Str(ref r, p); break;
                case "sections":
                    sections = [];
                    var index = -1;
                    while (NextItem(ref r, p, ref index, DashboardRules.MaxSections, out var item)) sections.Add(ReadSection(ref r, item));
                    break;
                default: throw Unknown(name, path);
            }
        }
        if (kind != "grid") throw Bad("'kind' must be \"grid\".", path + ".kind");
        return sections ?? throw Bad("'sections' is required.", path);
    }

    private static DashboardSection ReadSection(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? id = null;
        LocalText? title = null;
        bool? collapsed = null;
        List<GridItem>? items = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "id": id = Str(ref r, p); break;
                case "title": title = Local(ref r, p); break;
                case "collapsed": collapsed = Bool(ref r, p); break;
                case "items":
                    items = [];
                    var index = -1;
                    while (NextItem(ref r, p, ref index, DashboardRules.MaxElements, out var item)) items.Add(ReadGridItem(ref r, item));
                    break;
                default: throw Unknown(name, path);
            }
        }
        return new DashboardSection
        {
            Id = id ?? throw Bad("'id' is required.", path), Title = title, Collapsed = collapsed, Items = items ?? throw Bad("'items' is required.", path),
        };
    }

    private static GridItem ReadGridItem(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? element = null;
        int? x = null, y = null, w = null, h = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "element": element = Str(ref r, p); break;
                case "x": x = Int(ref r, p); break;
                case "y": y = Int(ref r, p); break;
                case "w": w = Int(ref r, p); break;
                case "h": h = Int(ref r, p); break;
                default: throw Unknown(name, path);
            }
        }
        if (element is null || x is null || y is null || w is null || h is null) throw Bad("'element', 'x', 'y', 'w' and 'h' are required.", path);
        return new GridItem(element, x.Value, y.Value, w.Value, h.Value);
    }

    private static string ReadContext(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? entity = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            if (name != "entity") throw Unknown(name, path);
            entity = Str(ref r, p);
        }
        return entity ?? throw Bad("'entity' is required.", path);
    }

    private static List<DashboardLink> ReadLinks(ref Utf8JsonReader r, string path)
    {
        var list = new List<DashboardLink>();
        var index = -1;
        while (NextItem(ref r, path, ref index, DashboardRules.MaxLinks, out var item))
        {
            StartObject(ref r, item);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            LocalText? title = null;
            string? target = null;
            bool? keepTime = null, keepVariables = null;
            while (NextProperty(ref r, item, seen, out var name, out var p))
            {
                switch (name)
                {
                    case "title": title = Local(ref r, p); break;
                    case "target": target = Str(ref r, p); break;
                    case "keepTime": keepTime = Bool(ref r, p); break;
                    case "keepVariables": keepVariables = Bool(ref r, p); break;
                    default: throw Unknown(name, item);
                }
            }
            list.Add(new DashboardLink
            {
                Title = title ?? throw Bad("'title' is required.", item), Target = target ?? throw Bad("'target' is required.", item),
                KeepTime = keepTime, KeepVariables = keepVariables,
            });
        }
        return list;
    }

    private static DashboardKiosk ReadKiosk(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? density = null, theme = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "density": density = OneOf(ref r, p, "normal", "tv"); break;
                case "theme": theme = OneOf(ref r, p, "auto", "dark", "light"); break;
                default: throw Unknown(name, path);
            }
        }
        return new DashboardKiosk(density, theme);
    }

    private static string OneOf(ref Utf8JsonReader r, string path, params string[] allowed)
    {
        var s = Str(ref r, path);
        return Array.IndexOf(allowed, s) >= 0 ? s : throw Bad($"Expected one of {string.Join(", ", allowed)}.", path);
    }

    private static List<KeyValuePair<string, DashboardWidget>> ReadElements(ref Utf8JsonReader r, string path, Source source)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<KeyValuePair<string, DashboardWidget>>();
        while (NextProperty(ref r, path, seen, out var id, out var p))
        {
            if (list.Count >= DashboardRules.MaxElements) throw Bad($"At most {DashboardRules.MaxElements} elements.", path);
            if (!DashboardRules.IsId(id)) throw Bad($"'{Clip(id)}' is not a valid element id ([A-Za-z][A-Za-z0-9_-]{{0,63}}).", path);
            list.Add(new(id, ReadWidget(ref r, p, source)));
        }
        return list;
    }
}
