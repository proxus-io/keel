using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Keel.Runtime.Dashboards;

/// <summary>The writer of <see cref="DashboardJson"/>: properties in contract order, omitted values stay omitted.</summary>
public static partial class DashboardJson
{
    /// <summary>Stored documents keep non-ASCII text as is (jsonb; responses are <c>application/json</c>).</summary>
    internal static readonly JavaScriptEncoder WriterEncoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;

    /// <summary>The compact JSON of <paramref name="doc"/> (the stored form).</summary>
    public static string ToJson(DashboardDocument doc)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = WriterEncoder, MaxDepth = ReaderOptions.MaxDepth }))
            Write(w, doc);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Writes <paramref name="doc"/>; <paramref name="stubs"/> are written as <c>{"type"}</c> only (widgets the reader may not see).</summary>
    public static void Write(Utf8JsonWriter w, DashboardDocument doc, IReadOnlySet<string>? stubs = null)
    {
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(doc);
        w.WriteStartObject();
        w.WriteString("schema", DashboardDocument.Schema);
        Local(w, "title", doc.Title);
        Local(w, "description", doc.Description);
        Strings(w, "tags", doc.Tags);
        if (doc.Folder is not null) w.WriteString("folder", doc.Folder);
        WriteTime(w, doc.Time);
        if (doc.Variables is { } variables)
        {
            w.WriteStartArray("variables");
            foreach (var v in variables) WriteVariable(w, v);
            w.WriteEndArray();
        }
        w.WriteStartObject("elements");
        foreach (var (id, widget) in doc.Elements)
        {
            w.WritePropertyName(id);
            if (stubs is not null && stubs.Contains(id))
            {
                w.WriteStartObject();
                w.WriteString("type", widget.Type);
                w.WriteEndObject();
            }
            else WriteWidget(w, widget);
        }
        w.WriteEndObject();
        w.WriteStartObject("layout");
        w.WriteString("kind", "grid");
        w.WriteStartArray("sections");
        foreach (var s in doc.Sections)
        {
            w.WriteStartObject();
            w.WriteString("id", s.Id);
            Local(w, "title", s.Title);
            Bool(w, "collapsed", s.Collapsed);
            w.WriteStartArray("items");
            foreach (var i in s.Items)
            {
                w.WriteStartObject();
                w.WriteString("element", i.Element);
                w.WriteNumber("x", i.X);
                w.WriteNumber("y", i.Y);
                w.WriteNumber("w", i.W);
                w.WriteNumber("h", i.H);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        if (doc.ContextEntity is { } context)
        {
            w.WriteStartObject("context");
            w.WriteString("entity", context);
            w.WriteEndObject();
        }
        WriteLinks(w, doc.Links);
        if (doc.Kiosk is { } kiosk)
        {
            w.WriteStartObject("kiosk");
            if (kiosk.Density is not null) w.WriteString("density", kiosk.Density);
            if (kiosk.Theme is not null) w.WriteString("theme", kiosk.Theme);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private static void WriteTime(Utf8JsonWriter w, DashboardTime t)
    {
        w.WriteStartObject("time");
        w.WriteString("from", t.From);
        if (t.To is not null) w.WriteString("to", t.To);
        if (t.Zone is not null) w.WriteString("zone", t.Zone);
        if (t.Refresh is { } refresh) w.WriteNumber("refresh", refresh);
        Strings(w, "quickRanges", t.QuickRanges);
        Bool(w, "editable", t.Editable);
        w.WriteEndObject();
    }

    private static void WriteVariable(Utf8JsonWriter w, DashboardVariable v)
    {
        w.WriteStartObject();
        w.WriteString("kind", v switch { ObjectVariable => "object", ChoiceVariable => "choice", _ => "text" });
        w.WriteString("name", v.Name);
        Local(w, "label", v.Label);
        Bool(w, "hidden", v.Hidden);
        switch (v)
        {
            case ObjectVariable o:
                w.WriteString("entity", o.Entity);
                RawProperty(w, "filter", o.Filter);
                if (o.Parent is not null) w.WriteString("parent", o.Parent);
                if (o.ParentMember is not null) w.WriteString("parentMember", o.ParentMember);
                Bool(w, "multi", o.Multi);
                Bool(w, "includeAll", o.IncludeAll);
                if (o.DefaultToken is not null) w.WriteString("default", o.DefaultToken);
                else Strings(w, "default", o.Default);
                break;
            case ChoiceVariable c:
                w.WriteStartArray("options");
                foreach (var option in c.Options)
                {
                    w.WriteStartObject();
                    w.WriteString("value", option.Value);
                    Local(w, "label", option.Label);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                Bool(w, "multi", c.Multi);
                Strings(w, "default", c.Default);
                break;
            case TextVariable t:
                if (t.Default is not null) w.WriteString("default", t.Default);
                break;
        }
        w.WriteEndObject();
    }

    private static void WriteWidget(Utf8JsonWriter w, DashboardWidget widget)
    {
        w.WriteStartObject();
        w.WriteString("type", widget.Type);
        Local(w, "title", widget.Title);
        Local(w, "description", widget.Description);
        if (widget.Queries is { } queries)
        {
            w.WriteStartArray("queries");
            foreach (var q in queries) WriteQuery(w, q);
            w.WriteEndArray();
        }
        if (widget.Time is { } time)
        {
            w.WriteStartObject("time");
            w.WriteString("from", time.From);
            if (time.To is not null) w.WriteString("to", time.To);
            if (time.Zone is not null) w.WriteString("zone", time.Zone);
            Bool(w, "hideTime", time.HideTime);
            w.WriteEndObject();
        }
        if (widget.FieldConfig is { } fc)
        {
            w.WriteStartObject("fieldConfig");
            if (fc.Defaults is { } defaults)
            {
                w.WritePropertyName("defaults");
                WriteDefaults(w, defaults);
            }
            if (fc.Overrides is { } overrides)
            {
                w.WriteStartArray("overrides");
                foreach (var o in overrides)
                {
                    w.WriteStartObject();
                    w.WriteStartObject("match");
                    if (o.Match.Ref is not null) w.WriteString("ref", o.Match.Ref);
                    if (o.Match.Field is not null) w.WriteString("field", o.Match.Field);
                    if (o.Match.Series is not null) w.WriteString("series", o.Match.Series);
                    w.WriteEndObject();
                    w.WritePropertyName("set");
                    WriteDefaults(w, o.Set);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        RawProperty(w, "options", widget.Options);
        WriteLinks(w, widget.Links);
        Bool(w, "crossFilter", widget.CrossFilter);
        WriteTransformations(w, widget.Transformations);
        w.WriteEndObject();
    }

    /// <summary>One widget query as JSON (also used by the batch query and schedule sources).</summary>
    public static void WriteQuery(Utf8JsonWriter w, WidgetQuery q)
    {
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(q);
        w.WriteStartObject();
        w.WriteString("ref", q.Ref);
        Bool(w, "hidden", q.Hidden);
        switch (q)
        {
            case EntityQuery e:
                w.WriteString("source", "entity");
                w.WriteString("entity", e.Entity);
                RawProperty(w, "filter", e.Filter);
                if (e.TimeField is not null) w.WriteString("timeField", e.TimeField);
                if (e.GroupBy is not null) w.WriteString("groupBy", e.GroupBy);
                if (e.Aggregates is { } aggregates)
                {
                    w.WriteStartArray("aggregates");
                    foreach (var a in aggregates)
                    {
                        w.WriteStartObject();
                        if (a.Field is not null) w.WriteString("field", a.Field);
                        w.WriteString("fn", a.Fn);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                Strings(w, "select", e.Select);
                if (e.Sort is { } sort)
                {
                    w.WriteStartArray("sort");
                    foreach (var s in sort)
                    {
                        w.WriteStartObject();
                        w.WriteString("field", s.Field);
                        Bool(w, "desc", s.Desc);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                if (e.Take is { } take) w.WriteNumber("take", take);
                Bool(w, "compare", e.Compare);
                break;
            case TelemetryQuery t:
                w.WriteString("source", "telemetry");
                w.WriteString("entity", t.Entity);
                RawProperty(w, "filter", t.Filter);
                Series(w, t.Series);
                if (t.SplitBy is not null) w.WriteString("splitBy", t.SplitBy);
                if (t.Top is { } top) w.WriteNumber("top", top);
                if (t.Bucket is not null) w.WriteString("bucket", t.Bucket);
                Live(w, t.Live);
                break;
            case LatestQuery l:
                w.WriteString("source", "latest");
                w.WriteString("entity", l.Entity);
                Ids(w, "ids", l.Ids, single: false);
                Strings(w, "series", l.Series);
                if (l.Within is not null) w.WriteString("within", l.Within);
                Live(w, l.Live);
                break;
            case ObjectSeriesQuery o:
                w.WriteString("source", "objectSeries");
                w.WriteString("entity", o.Entity);
                Ids(w, "id", o.Id, single: true);
                Series(w, o.Series);
                if (o.Bucket is not null) w.WriteString("bucket", o.Bucket);
                Live(w, o.Live);
                break;
            case AlarmQuery a:
                w.WriteString("source", "alarms");
                if (a.State is not null) w.WriteString("state", a.State);
                if (a.MinSeverity is not null) w.WriteString("minSeverity", a.MinSeverity);
                if (a.Entity is not null) w.WriteString("entity", a.Entity);
                if (a.Ids is { } ids) Ids(w, "ids", ids, single: false);
                if (a.Take is { } alarmTake) w.WriteNumber("take", alarmTake);
                break;
            case ExpressionQuery x:
                w.WriteString("source", "expression");
                w.WriteString("expression", x.Expression);
                Local(w, "name", x.Name);
                if (x.Unit is not null) w.WriteString("unit", x.Unit);
                break;
        }
        w.WriteEndObject();
    }

    private static void Series(Utf8JsonWriter w, IReadOnlyList<SeriesSpec> series)
    {
        w.WriteStartArray("series");
        foreach (var s in series)
        {
            w.WriteStartObject();
            w.WriteString("field", s.Field);
            w.WriteString("fn", s.Fn);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void Live(Utf8JsonWriter w, LiveSpec? live)
    {
        if (live is null) return;
        w.WriteStartObject("live");
        w.WriteString("mode", live.Mode);
        if (live.MaxHz is { } hz) w.WriteNumber("maxHz", hz);
        w.WriteEndObject();
    }

    private static void Ids(Utf8JsonWriter w, string name, IdsRef ids, bool single)
    {
        if (ids.Param is { } param)
        {
            w.WriteStartObject(name);
            w.WriteString("param", param);
            w.WriteEndObject();
        }
        else if (single) w.WriteString(name, ids.Ids![0]);
        else Strings(w, name, ids.Ids);
    }

    private static void WriteDefaults(Utf8JsonWriter w, FieldDefaults d)
    {
        w.WriteStartObject();
        Local(w, "displayName", d.DisplayName);
        if (d.Unit is not null) w.WriteString("unit", d.Unit);
        if (d.Decimals is { } decimals) w.WriteNumber("decimals", decimals);
        if (d.Min is { } min) w.WriteNumber("min", min);
        if (d.Max is { } max) w.WriteNumber("max", max);
        if (d.Thresholds is { } thresholds)
        {
            w.WriteStartArray("thresholds");
            foreach (var t in thresholds)
            {
                w.WriteStartObject();
                if (t.Value is { } value) w.WriteNumber("value", value); else w.WriteNull("value");
                w.WriteString("color", t.Color);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (d.ThresholdsStyle is not null) w.WriteString("thresholdsStyle", d.ThresholdsStyle);
        if (d.Mappings is { } mappings)
        {
            w.WriteStartArray("mappings");
            foreach (var m in mappings)
            {
                w.WriteStartObject();
                w.WriteString("type", m.Type);
                if (m.Value is not null) w.WriteString("value", m.Value);
                if (m.From is { } from) w.WriteNumber("from", from);
                if (m.To is { } to) w.WriteNumber("to", to);
                Local(w, "text", m.Text);
                if (m.Color is not null) w.WriteString("color", m.Color);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        if (d.Color is { } color)
        {
            w.WriteStartObject("color");
            w.WriteString("mode", color.Mode);
            if (color.Fixed is not null) w.WriteString("fixed", color.Fixed);
            w.WriteEndObject();
        }
        if (d.NoValue is not null) w.WriteString("noValue", d.NoValue);
        if (d.AxisPlacement is not null) w.WriteString("axisPlacement", d.AxisPlacement);
        if (d.AxisSoftMin is { } softMin) w.WriteNumber("axisSoftMin", softMin);
        if (d.AxisSoftMax is { } softMax) w.WriteNumber("axisSoftMax", softMax);
        w.WriteEndObject();
    }

    private static void WriteLinks(Utf8JsonWriter w, IReadOnlyList<DashboardLink>? links)
    {
        if (links is null) return;
        w.WriteStartArray("links");
        foreach (var l in links)
        {
            w.WriteStartObject();
            Local(w, "title", l.Title);
            w.WriteString("target", l.Target);
            Bool(w, "keepTime", l.KeepTime);
            Bool(w, "keepVariables", l.KeepVariables);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>Writes <paramref name="text"/> as a string or an object of language → text (nothing when null).</summary>
    public static void Local(Utf8JsonWriter w, string name, LocalText? text)
    {
        ArgumentNullException.ThrowIfNull(w);
        if (text is null) return;
        if (text.Plain is not null)
        {
            w.WriteString(name, text.Plain);
            return;
        }
        w.WriteStartObject(name);
        foreach (var (tag, value) in text.ByLanguage ?? []) w.WriteString(tag, value);
        w.WriteEndObject();
    }

    private static void Strings(Utf8JsonWriter w, string name, IReadOnlyList<string>? values)
    {
        if (values is null) return;
        w.WriteStartArray(name);
        foreach (var v in values) w.WriteStringValue(v);
        w.WriteEndArray();
    }

    private static void Bool(Utf8JsonWriter w, string name, bool? value)
    {
        if (value is { } b) w.WriteBoolean(name, b);
    }

    private static void RawProperty(Utf8JsonWriter w, string name, string? json)
    {
        if (json is null) return;
        w.WritePropertyName(name);
        w.WriteRawValue(json, skipInputValidation: true);
    }
}
