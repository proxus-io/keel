using System.Globalization;
using System.Text;
using System.Text.Json;
using Keel.Query;
using Keel.Runtime.Json;
using Keel.Views;

namespace Keel.Runtime.Views;

/// <summary>
/// Handwritten, strict reader/writer of view diffs (no serializer, no reflection). Unknown or duplicate properties, unknown ops or
/// node types and limit violations raise <see cref="CriteriaFormatException"/> (400) with a JSONPath-like location.
/// <code>
/// layer file: {"keelViews":1,"views":{"Inventory.Product.DetailView":[op,...]}}     DB row / PUT body: [op,...] / {"ops":[op,...]}
/// {"op":"insertAfter","anchor":"Price","node":Node}        {"op":"insertFirst","parent":"group:Pricing","node":Node}
/// {"op":"move","id":"Cost","parent":"tab:Pricing","after":"Price"|null}   {"op":"remove","id":"Cost"}
/// {"op":"replace","id":"Cost","node":Node}                  {"op":"setProp","id":"Price"|"$view","prop":"caption","value":json}
/// Node = {"type":"group|tabs|tab|item|collection|space|column","id","caption"?,"showCaption"?,"columns"?,"span"?,
///         "editorAlias"?,"readOnly"?,"display"?,"width"?,"visible"?,"children"?:[Node]}
/// </code>
/// A caption is a string or per-locale texts <c>{"en":"..","tr":".."}</c> (<see cref="LayerCaptions"/>).
/// Limits: body ≤ 64 KB, ≤ 500 ops per view, node depth ≤ 8, ids ≤ 128 chars, captions ≤ 200 chars.
/// </summary>
public static class ViewDiffJson
{
    public const int MaxBodyBytes = 64 * 1024;
    public const int MaxOps = 500;
    public const int MaxViews = 1000;

    private static JsonReaderOptions Options => new() { MaxDepth = 64 };

    public static IReadOnlyDictionary<string, IReadOnlyList<ViewOp>> ParseLayer(string json) => ParseLayer(Encoding.UTF8.GetBytes(json));

    /// <summary>An app layer file: <c>{"keelViews":1,"views":{viewId:[op,...]}}</c>.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<ViewOp>> ParseLayer(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxBodyBytes * 16) throw new CriteriaFormatException("The view layer is too large.", "$");
        var reader = new Utf8JsonReader(utf8, Options);
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        var views = new Dictionary<string, IReadOnlyList<ViewOp>>(StringComparer.Ordinal);
        bool version = false, seenViews = false;
        while (true)
        {
            JsonReading.Next(ref reader, "$");
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, "$");
            JsonReading.Next(ref reader, "$." + name);
            switch (name)
            {
                case "keelViews" when !version:
                    if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var v) || v != 1)
                        throw new CriteriaFormatException("Unsupported view layer version (expected 1).", "$.keelViews");
                    version = true;
                    break;
                case "views" when !seenViews:
                    seenViews = true;
                    JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$.views", "an object");
                    while (true)
                    {
                        JsonReading.Next(ref reader, "$.views");
                        if (reader.TokenType == JsonTokenType.EndObject) break;
                        var viewId = JsonReading.ReadPropertyName(ref reader, "$.views");
                        var path = "$.views['" + ViewRules.Clip(viewId) + "']";
                        if (!ViewRules.IsValidId(viewId)) throw new CriteriaFormatException("Invalid view id.", path);
                        if (views.ContainsKey(viewId)) throw new CriteriaFormatException("Duplicate view.", path);
                        if (views.Count >= MaxViews) throw new CriteriaFormatException($"More than {MaxViews} views.", path);
                        JsonReading.Next(ref reader, path);
                        views[viewId] = ReadOps(ref reader, path);
                    }
                    break;
                default:
                    throw new CriteriaFormatException($"Unknown or duplicate property '{ViewRules.Clip(name)}'.", "$");
            }
        }
        if (!version) throw new CriteriaFormatException("Missing 'keelViews'.", "$");
        JsonReading.End(ref reader);
        return views;
    }

    /// <summary>One view's ops: <c>[op,...]</c>, or <c>{"ops":[op,...]}</c> when <paramref name="wrapped"/>.</summary>
    public static IReadOnlyList<ViewOp> ParseOps(ReadOnlySpan<byte> utf8, bool wrapped = false)
    {
        if (utf8.Length > MaxBodyBytes) throw new CriteriaFormatException($"The view diff exceeds {MaxBodyBytes} bytes.", "$");
        var reader = new Utf8JsonReader(utf8, Options);
        JsonReading.Start(ref reader);
        IReadOnlyList<ViewOp>? ops = null;
        if (!wrapped) ops = ReadOps(ref reader, "$");
        else
        {
            JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
            while (true)
            {
                JsonReading.Next(ref reader, "$");
                if (reader.TokenType == JsonTokenType.EndObject) break;
                var name = JsonReading.ReadPropertyName(ref reader, "$");
                if (name != "ops" || ops is not null) throw new CriteriaFormatException($"Unknown or duplicate property '{ViewRules.Clip(name)}'.", "$");
                JsonReading.Next(ref reader, "$.ops");
                ops = ReadOps(ref reader, "$.ops");
            }
            if (ops is null) throw new CriteriaFormatException("Missing 'ops'.", "$");
        }
        JsonReading.End(ref reader);
        return ops;
    }

    public static IReadOnlyList<ViewOp> ParseOps(string json) => ParseOps(Encoding.UTF8.GetBytes(json));

    private static List<ViewOp> ReadOps(ref Utf8JsonReader reader, string path)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartArray, path, "an array of ops");
        var ops = new List<ViewOp>();
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndArray) return ops;
            if (ops.Count >= MaxOps) throw new CriteriaFormatException($"More than {MaxOps} ops.", path);
            ops.Add(ReadOp(ref reader, path + "[" + ops.Count.ToString(CultureInfo.InvariantCulture) + "]"));
        }
    }

    private static ViewOp ReadOp(ref Utf8JsonReader reader, string path)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, path, "an op object");
        string? op = null, anchor = null, parent = null, id = null, after = null, prop = null;
        LayoutNode? node = null;
        ViewPropValue? value = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, path);
            if (!seen.Add(name)) throw new CriteriaFormatException($"Duplicate property '{ViewRules.Clip(name)}'.", path);
            var at = path + "." + name;
            JsonReading.Next(ref reader, at);
            switch (name)
            {
                case "op": op = JsonReading.ReadString(ref reader, at); break;
                case "anchor": anchor = ReadId(ref reader, at); break;
                case "parent": parent = reader.TokenType == JsonTokenType.Null ? null : ReadId(ref reader, at); break;
                case "id": id = ReadId(ref reader, at); break;
                case "after": after = reader.TokenType == JsonTokenType.Null ? null : ReadId(ref reader, at); break;
                case "prop": prop = ReadId(ref reader, at); break;
                case "node": node = ReadNode(ref reader, at, 1); break;
                case "value": value = ReadValue(ref reader, at); break;
                default: throw new CriteriaFormatException($"Unknown property '{ViewRules.Clip(name)}'.", path);
            }
        }
        bool Only(params string[] allowed) => seen.All(s => s == "op" || allowed.Contains(s));
        ViewOp? result = op switch
        {
            "insertAfter" when anchor is not null && node is not null && Only("anchor", "node") => new InsertAfterOp(anchor, node),
            "insertFirst" when parent is not null && node is not null && Only("parent", "node") => new InsertFirstOp(parent, node),
            "move" when id is not null && Only("id", "parent", "after") => new MoveOp(id, parent, after),
            "remove" when id is not null && Only("id") => new RemoveOp(id),
            "replace" when id is not null && node is not null && Only("id", "node") => new ReplaceOp(id, node),
            "setProp" when id is not null && prop is not null && value is not null && Only("id", "prop", "value") => new SetPropOp(id, prop, value),
            null => throw new CriteriaFormatException("Missing 'op'.", path),
            "insertAfter" or "insertFirst" or "move" or "remove" or "replace" or "setProp" => null,
            _ => throw new CriteriaFormatException($"Unknown op '{ViewRules.Clip(op)}'.", path),
        };
        return result ?? throw new CriteriaFormatException($"Missing or unexpected properties for op '{op}'.", path);
    }

    private static string ReadId(ref Utf8JsonReader reader, string path)
    {
        var s = JsonReading.ReadString(ref reader, path);
        return s.Length is > 0 and <= ViewRules.MaxIdLength ? s : throw new CriteriaFormatException("Invalid id.", path);
    }

    private static LayoutNode ReadNode(ref Utf8JsonReader reader, string path, int depth)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, path, "a node object");
        if (depth > ViewRules.MaxDepth) throw new CriteriaFormatException($"Node nesting exceeds {ViewRules.MaxDepth} levels.", path);
        LayoutNodeType? type = null;
        string? id = null, caption = null, editorAlias = null, display = null;
        IReadOnlyDictionary<string, string>? captions = null;
        bool showCaption = true, readOnly = false, visible = true;
        int columns = 1, span = 1;
        int? width = null;
        AggregateFunction? summary = null;
        var children = new List<LayoutNode>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, path);
            if (!seen.Add(name)) throw new CriteriaFormatException($"Duplicate property '{ViewRules.Clip(name)}'.", path);
            var at = path + "." + name;
            JsonReading.Next(ref reader, at);
            switch (name)
            {
                case "type":
                    var t = JsonReading.ReadString(ref reader, at);
                    type = ViewRules.ParseType(t) ?? throw new CriteriaFormatException($"Unknown node type '{ViewRules.Clip(t)}'.", at);
                    break;
                case "id": id = ReadId(ref reader, at); break;
                case "caption" when reader.TokenType == JsonTokenType.StartObject: captions = LayerCaptions.Read(ref reader, at, out caption); break;
                case "caption": caption = ReadCaption(ref reader, at); break;
                case "showCaption": showCaption = ReadBool(ref reader, at); break;
                case "columns": columns = ReadInt(ref reader, at); break;
                case "span": span = ReadInt(ref reader, at); break;
                case "editorAlias": editorAlias = reader.TokenType == JsonTokenType.Null ? null : ReadId(ref reader, at); break;
                case "readOnly": readOnly = ReadBool(ref reader, at); break;
                case "display": display = JsonReading.ReadString(ref reader, at); break;
                case "width": width = reader.TokenType == JsonTokenType.Null ? null : ReadInt(ref reader, at); break;
                case "visible": visible = ReadBool(ref reader, at); break;
                case "summary":
                    summary = reader.TokenType == JsonTokenType.Null ? null
                        : ViewRules.ParseSummary(JsonReading.ReadString(ref reader, at)) ?? throw new CriteriaFormatException("Expected count, sum, min, max or avg.", at);
                    break;
                case "panel": JsonReading.ReadString(ref reader, at); break; // informational: the panel is named by its id
                case "children":
                    JsonReading.Expect(ref reader, JsonTokenType.StartArray, at, "an array of nodes");
                    while (true)
                    {
                        JsonReading.Next(ref reader, at);
                        if (reader.TokenType == JsonTokenType.EndArray) break;
                        if (children.Count >= MaxOps) throw new CriteriaFormatException("Too many children.", at);
                        children.Add(ReadNode(ref reader, at + "[" + children.Count.ToString(CultureInfo.InvariantCulture) + "]", depth + 1));
                    }
                    break;
                default: throw new CriteriaFormatException($"Unknown property '{ViewRules.Clip(name)}'.", path);
            }
        }
        if (type is null || id is null) throw new CriteriaFormatException("A node needs 'type' and 'id'.", path);
        return new LayoutNode
        {
            Id = id, Type = type.Value, Caption = caption, Captions = captions, ShowCaption = showCaption, Columns = columns, Span = span, EditorAlias = editorAlias,
            ReadOnly = readOnly, Display = display, Width = width, Visible = visible, Summary = summary, Children = children,
        };
    }

    private static string? ReadCaption(ref Utf8JsonReader reader, string path)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        var s = JsonReading.ReadString(ref reader, path);
        return s.Length <= ViewRules.MaxCaptionLength ? s : throw new CriteriaFormatException($"Caption exceeds {ViewRules.MaxCaptionLength} characters.", path);
    }

    private static bool ReadBool(ref Utf8JsonReader reader, string path) => reader.TokenType switch
    {
        JsonTokenType.True => true,
        JsonTokenType.False => false,
        _ => throw new CriteriaFormatException("Expected true or false.", path),
    };

    private static int ReadInt(ref Utf8JsonReader reader, string path) =>
        reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var v) ? v : throw new CriteriaFormatException("Expected an integer.", path);

    private static ViewPropValue ReadValue(ref Utf8JsonReader reader, string path)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null: return ViewPropValue.Null;
            case JsonTokenType.True: return ViewPropValue.Of(true);
            case JsonTokenType.False: return ViewPropValue.Of(false);
            case JsonTokenType.Number:
                return reader.TryGetInt64(out var n) ? ViewPropValue.Of(n) : throw new CriteriaFormatException("Expected an integer.", path);
            case JsonTokenType.String:
                var s = JsonReading.ReadString(ref reader, path);
                return s.Length <= ViewRules.MaxCaptionLength ? ViewPropValue.Of(s) : throw new CriteriaFormatException("Value is too long.", path);
            case JsonTokenType.StartObject:
                var captions = LayerCaptions.Read(ref reader, path, out var fallback);
                return ViewPropValue.Of(captions, fallback);
            case JsonTokenType.StartArray:
                var sort = new List<ViewSort>();
                while (true)
                {
                    JsonReading.Next(ref reader, path);
                    if (reader.TokenType == JsonTokenType.EndArray) return ViewPropValue.Of(sort);
                    if (sort.Count >= JsonLimits.MaxSortSpecs) throw new CriteriaFormatException("Too many sort entries.", path);
                    sort.Add(ReadSort(ref reader, path + "[" + sort.Count.ToString(CultureInfo.InvariantCulture) + "]"));
                }
            default: throw new CriteriaFormatException("Unsupported value.", path);
        }
    }

    private static ViewSort ReadSort(ref Utf8JsonReader reader, string path)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, path, "{\"member\",\"desc\"}");
        string? member = null;
        bool? desc = null;
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, path);
            JsonReading.Next(ref reader, path + "." + name);
            if (name == "member" && member is null) member = ReadId(ref reader, path + ".member");
            else if (name == "desc" && desc is null) desc = ReadBool(ref reader, path + ".desc");
            else throw new CriteriaFormatException($"Unknown or duplicate property '{ViewRules.Clip(name)}'.", path);
        }
        return new ViewSort(member ?? throw new CriteriaFormatException("Missing 'member'.", path), desc ?? false);
    }

    public static string ToJson(IReadOnlyList<ViewOp> ops)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer)) WriteOps(w, ops);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static void WriteOps(Utf8JsonWriter w, IReadOnlyList<ViewOp> ops)
    {
        w.WriteStartArray();
        foreach (var op in ops)
        {
            w.WriteStartObject();
            w.WriteString("op", op.Kind);
            switch (op)
            {
                case InsertAfterOp a: w.WriteString("anchor", a.Anchor); w.WritePropertyName("node"); WriteNode(w, a.Node); break;
                case InsertFirstOp f: w.WriteString("parent", f.Parent); w.WritePropertyName("node"); WriteNode(w, f.Node); break;
                case MoveOp m:
                    w.WriteString("id", m.Id);
                    if (m.Parent is not null) w.WriteString("parent", m.Parent);
                    if (m.After is null) w.WriteNull("after"); else w.WriteString("after", m.After);
                    break;
                case RemoveOp r: w.WriteString("id", r.Id); break;
                case ReplaceOp r: w.WriteString("id", r.Id); w.WritePropertyName("node"); WriteNode(w, r.Node); break;
                case SetPropOp s:
                    w.WriteString("id", s.Id);
                    w.WriteString("prop", s.Prop);
                    w.WritePropertyName("value");
                    WriteValue(w, s.Value);
                    break;
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteValue(Utf8JsonWriter w, ViewPropValue v)
    {
        switch (v.Kind)
        {
            case ViewPropKind.String: w.WriteStringValue(v.String); break;
            case ViewPropKind.Number: w.WriteNumberValue(v.Number); break;
            case ViewPropKind.Boolean: w.WriteBooleanValue(v.Boolean); break;
            case ViewPropKind.Captions: LayerCaptions.Write(w, v.String, v.Captions); break;
            case ViewPropKind.Sort:
                w.WriteStartArray();
                foreach (var s in v.Sort!)
                {
                    w.WriteStartObject();
                    w.WriteString("member", s.Member);
                    if (s.Descending) w.WriteBoolean("desc", true);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                break;
            default: w.WriteNullValue(); break;
        }
    }

    /// <summary>A node in the diff format (defaults omitted).</summary>
    public static void WriteNode(Utf8JsonWriter w, LayoutNode n)
    {
        w.WriteStartObject();
        w.WriteString("type", ViewRules.TypeName(n.Type));
        w.WriteString("id", n.Id);
        if (n.Caption is not null)
        {
            w.WritePropertyName("caption");
            LayerCaptions.Write(w, n.Caption, n.Captions);
        }
        if (!n.ShowCaption) w.WriteBoolean("showCaption", false);
        if (n.Columns != 1) w.WriteNumber("columns", n.Columns);
        if (n.Span != 1) w.WriteNumber("span", n.Span);
        if (n.EditorAlias is not null) w.WriteString("editorAlias", n.EditorAlias);
        if (n.ReadOnly) w.WriteBoolean("readOnly", true);
        if (n.Display is not null) w.WriteString("display", n.Display);
        if (n.Width is { } width) w.WriteNumber("width", width);
        if (!n.Visible) w.WriteBoolean("visible", false);
        if (n.Summary is { } summary) w.WriteString("summary", ViewRules.SummaryName(summary));
        if (n.Children.Count > 0)
        {
            w.WriteStartArray("children");
            foreach (var c in n.Children) WriteNode(w, c);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }
}
