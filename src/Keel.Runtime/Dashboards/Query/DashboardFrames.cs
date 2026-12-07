using System.Globalization;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.I18n;

namespace Keel.Runtime.Dashboards.Query;

/// <summary>
/// Shapes the answers of the regular query APIs into column frames (wire <c>DataFrame</c>): rows (one field per column), groups / totals
/// (key, count, one field per aggregate), bucketed series (time first, one field per series value and split key), latest values (one row
/// per object: id, then value and time per series) and alarms (one row per alarm). Captions are the member captions in the viewer's
/// language, units come from the member / series metadata, and entity / member are set for drill-down.
/// </summary>
public sealed class DashboardFrames(ModelRegistry registry, TextSource text)
{
    public const string CountField = "count", TimeField = "time", IdField = "id", OtherSeries = "$other";

    public DataFrame Rows(JsonElement root, WidgetQuery q, EntityDescriptor entity)
    {
        ArgumentNullException.ThrowIfNull(q);
        var frame = new DataFrame { Truncated = root.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String };
        var rows = root.GetProperty("rows");
        var columns = new List<string>();
        if (q.Select is { } select) columns.AddRange(select);
        else if (rows.GetArrayLength() > 0)
            foreach (var p in rows[0].EnumerateObject())
                if (!p.Name.StartsWith('$')) columns.Add(p.Name);
        var fields = columns.Select(c => frame.Add(Column(entity, c))).ToList();
        foreach (var row in rows.EnumerateArray())
            for (var i = 0; i < columns.Count; i++)
                fields[i].Values.Add(row.TryGetProperty(columns[i], out var v) ? Value(v, fields[i].Type) : null);
        return frame;
    }

    public DataFrame Groups(JsonElement root, WidgetQuery q, EntityDescriptor entity)
    {
        ArgumentNullException.ThrowIfNull(q);
        var frame = new DataFrame { Truncated = root.TryGetProperty("truncated", out var t) && t.ValueKind == JsonValueKind.True };
        var key = q.GroupBy is { } g ? frame.Add(Column(entity, g)) : null;
        // The row count is a field when asked for ({"fn":"count"}) or when nothing else is aggregated: a sum must not show up as two values.
        var wantsCount = q.Aggregates.Count == 0 || q.Aggregates.Any(a => a.Field is null);
        var count = wantsCount
            ? frame.Add(new FrameField(CountField, FrameFieldType.Number) { Caption = text.Find("ui:dashboards.count") ?? "Count", Entity = entity.Id })
            : null;
        var aggregates = new List<(FrameField Field, string Label)>();
        foreach (var a in q.Aggregates.Where(a => a.Field is not null))
        {
            var label = Label(a.Fn) + "(" + a.Field + ")";
            var (_, leaf) = DashboardParams.Resolve(entity, a.Field!, registry);
            var caption = Caption(entity, a.Field!);
            aggregates.Add((frame.Add(new FrameField(label, FrameFieldType.Number)
            {
                Caption = caption, Entity = entity.Id, Member = a.Field, Unit = a.Fn == "count" ? null : leaf?.Unit,
            }), label));
        }
        foreach (var group in root.GetProperty("groups").EnumerateArray())
        {
            if (key is not null) key.Values.Add(group.TryGetProperty("key", out var k) ? Value(k, key.Type) : null);
            count?.Values.Add(group.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : null);
            var values = group.GetProperty("aggregates");
            foreach (var (field, label) in aggregates)
                field.Values.Add(values.TryGetProperty(label, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null);
        }
        return frame;
    }

    /// <summary>The totals of a previous-period answer: <c>count</c> and every aggregate label.</summary>
    public static Dictionary<string, double?> Previous(JsonElement root)
    {
        var previous = new Dictionary<string, double?>(StringComparer.Ordinal);
        var groups = root.GetProperty("groups");
        if (groups.GetArrayLength() == 0) return previous;
        var total = groups[0];
        previous[CountField] = total.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : null;
        foreach (var p in total.GetProperty("aggregates").EnumerateObject())
            previous[p.Name] = p.Value.ValueKind == JsonValueKind.Number ? p.Value.GetDouble() : null;
        return previous;
    }

    /// <summary>A series answer (telemetry or one object's series). <paramref name="objectSeries"/>: the specs name series of the entity.</summary>
    public DataFrame Series(JsonElement root, WidgetQuery q, EntityDescriptor entity, bool objectSeries)
    {
        ArgumentNullException.ThrowIfNull(q);
        var frame = new DataFrame { Truncated = root.TryGetProperty("truncated", out var t) && t.ValueKind == JsonValueKind.True };
        var time = frame.Add(new FrameField(TimeField, FrameFieldType.Time) { Caption = text.Find("ui:dashboards.time") ?? "Time" });
        foreach (var ms in root.GetProperty("times").EnumerateArray()) time.Values.Add(ms.GetInt64());
        foreach (var labels in new[] { "dates", "shifts" })
            if (root.TryGetProperty(labels, out var list) && list.ValueKind == JsonValueKind.Array)
            {
                var f = frame.Add(new FrameField(labels == "dates" ? "date" : "shift", FrameFieldType.String));
                foreach (var x in list.EnumerateArray()) f.Values.Add(x.GetString());
            }
        var splitBy = root.TryGetProperty("splitBy", out var sb) && sb.ValueKind == JsonValueKind.String ? sb.GetString() : null;
        foreach (var s in root.GetProperty("series").EnumerateArray())
        {
            var other = s.TryGetProperty("other", out var o) && o.ValueKind == JsonValueKind.True;
            string? key = splitBy is null ? null : other ? OtherSeries
                : s.TryGetProperty("key", out var k) ? k.ValueKind == JsonValueKind.String ? k.GetString() : k.ValueKind == JsonValueKind.Null ? null : k.GetRawText()
                : null;
            var values = s.GetProperty("values");
            foreach (var spec in q.Series)
            {
                var label = Label(spec.Fn) + "(" + spec.Field + ")";
                string? caption, unit;
                if (objectSeries && entity.FindSeries(spec.Field!) is { } ts)
                {
                    caption = text.Find("series:" + entity.Id + "." + ts.Name) ?? ts.Caption;
                    unit = registry.UnitOf(entity, ts);
                }
                else
                {
                    caption = Caption(entity, spec.Field!);
                    unit = entity.FindMember(spec.Field!)?.Unit;
                }
                if (key is not null) caption = caption + " · " + (other ? text.Find("ui:dashboards.others") ?? "Others" : key);
                var field = frame.Add(new FrameField(label, FrameFieldType.Number)
                {
                    Caption = caption, Entity = entity.Id, Member = spec.Field, Series = key, Unit = spec.Fn == "count" ? null : unit,
                });
                if (values.TryGetProperty(label, out var arr))
                    foreach (var v in arr.EnumerateArray()) field.Values.Add(v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null);
            }
        }
        return frame;
    }

    /// <summary>Latest values: one row per readable object (in the order asked), value and reading time per series.</summary>
    public DataFrame Latest(JsonElement root, WidgetQuery q, EntityDescriptor entity, IReadOnlyList<Guid> order)
    {
        ArgumentNullException.ThrowIfNull(q);
        ArgumentNullException.ThrowIfNull(order);
        var frame = new DataFrame();
        var id = frame.Add(new FrameField(IdField, FrameFieldType.Id) { Entity = entity.Id, Caption = text.Entity(entity) });
        var items = root.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("id").GetGuid());
        var names = new List<string>();
        foreach (var item in items.Values)
            foreach (var p in item.GetProperty("values").EnumerateObject())
                if (!names.Contains(p.Name)) names.Add(p.Name);
        var columns = names.Select(n =>
        {
            var ts = entity.FindSeries(n);
            var caption = ts is null ? n : text.Find("series:" + entity.Id + "." + n) ?? ts.Caption;
            return (Name: n,
                Value: frame.Add(new FrameField(n, FrameFieldType.Number)
                    { Caption = caption, Entity = entity.Id, Member = n, Unit = ts is null ? null : registry.UnitOf(entity, ts) }),
                Time: frame.Add(new FrameField(n + ".time", FrameFieldType.Time) { Caption = caption, Entity = entity.Id, Member = n }));
        }).ToList();
        foreach (var objectId in order.Distinct())
        {
            if (!items.TryGetValue(objectId, out var item)) continue;
            id.Values.Add(objectId.ToString("D"));
            var values = item.GetProperty("values");
            foreach (var (name, value, time) in columns)
            {
                if (values.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object)
                {
                    value.Values.Add(v.TryGetProperty("value", out var x) && x.ValueKind == JsonValueKind.Number ? x.GetDouble() : null);
                    time.Values.Add(v.TryGetProperty("time", out var at) ? Epoch(at) : null);
                }
                else
                {
                    value.Values.Add(null);
                    time.Values.Add(null);
                }
            }
        }
        return frame;
    }

    private static readonly (string Name, FrameFieldType Type)[] AlarmColumns =
    [
        ("id", FrameFieldType.Id), ("rule", FrameFieldType.String), ("caption", FrameFieldType.String), ("severity", FrameFieldType.String),
        ("state", FrameFieldType.String), ("message", FrameFieldType.String), ("scopeEntity", FrameFieldType.String),
        ("scopeId", FrameFieldType.Id), ("scopeName", FrameFieldType.String), ("value", FrameFieldType.Number),
        ("raisedAt", FrameFieldType.Time), ("lastRaisedAt", FrameFieldType.Time), ("acknowledgedAt", FrameFieldType.Time),
        ("clearedAt", FrameFieldType.Time), ("shelved", FrameFieldType.Boolean), ("occurrences", FrameFieldType.Number),
        ("canHandle", FrameFieldType.Boolean),
    ];

    /// <summary>Alarms (newest first) limited to the scope ids when several were asked, at most <paramref name="take"/>.</summary>
    public static DataFrame Alarms(JsonElement root, IReadOnlyCollection<Guid>? scopes, int take)
    {
        var frame = new DataFrame();
        var fields = AlarmColumns.Select(c => frame.Add(new FrameField(c.Name, c.Type))).ToList();
        var rows = 0;
        foreach (var item in root.GetProperty("items").EnumerateArray())
        {
            if (scopes is { Count: > 1 } && !(item.TryGetProperty("scopeId", out var s) && s.TryGetGuid(out var g) && scopes.Contains(g))) continue;
            if (rows == take)
            {
                frame.Truncated = true;
                break;
            }
            rows++;
            for (var i = 0; i < AlarmColumns.Length; i++)
                fields[i].Values.Add(item.TryGetProperty(AlarmColumns[i].Name, out var v) ? Value(v, AlarmColumns[i].Type) : null);
        }
        if (root.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String && scopes is not { Count: > 1 }) frame.Truncated = true;
        return frame;
    }

    /// <summary>A column of an entity answer: type, caption, unit and drill-down entity / member from the metadata.</summary>
    public FrameField Column(EntityDescriptor entity, string path)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var (owner, leaf) = DashboardParams.Resolve(entity, path, registry);
        if (leaf is null)
        {
            var calculated = entity.FindCalculated(path);
            return new FrameField(path, calculated is null ? FrameFieldType.String : TypeOf(calculated.DataType))
            {
                Caption = calculated is null ? path : text.Calculated(calculated), Entity = entity.Id, Member = path,
            };
        }
        var type = TypeOf(leaf.DataType);
        var target = leaf.ReferenceEntityId ?? (leaf.IsKey ? owner!.Id : null);
        return new FrameField(path, type)
        {
            Caption = Caption(entity, path), Entity = type == FrameFieldType.Id && target is not null ? target : entity.Id,
            Member = path, Unit = leaf.Unit,
        };
    }

    /// <summary>The caption of a member path in the viewer's language (segments joined with " › ").</summary>
    public string Caption(EntityDescriptor entity, string path)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(path);
        var parts = new List<string>();
        var current = entity;
        foreach (var segment in path.Split('.'))
        {
            // A reference path names the reference without its "Id" ("Customer.Name" over CustomerId), like the list query API.
            var m = current?.FindMember(segment)
                ?? current?.Members.FirstOrDefault(r => r.ReferenceEntityId is not null && Keel.Runtime.Query.FieldResolver.ReferenceName(r) == segment);
            if (m is null) return parts.Count == 0 ? path : string.Join(" › ", parts) + " › " + segment;
            parts.Add(text.Member(m));
            current = m.ReferenceEntityId is { } next ? registry.Find(next) : null;
        }
        return string.Join(" › ", parts);
    }

    public static FrameFieldType TypeOf(DataType type) => type switch
    {
        DataType.Int32 or DataType.Int64 or DataType.Decimal or DataType.Double => FrameFieldType.Number,
        DataType.Boolean => FrameFieldType.Boolean,
        DataType.Guid => FrameFieldType.Id,
        DataType.DateTime => FrameFieldType.Time,
        _ => FrameFieldType.String,
    };

    public static string Label(string fn) => fn switch
    {
        "avg" => "Avg",
        "min" => "Min",
        "max" => "Max",
        "sum" => "Sum",
        "count" => "Count",
        "last" => "Last",
        _ => fn,
    };

    /// <summary>A JSON value as a frame value of <paramref name="type"/> (time: ISO → epoch ms; objects/arrays: their JSON text).</summary>
    public static object? Value(JsonElement v, FrameFieldType type) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => type == FrameFieldType.Time && v.TryGetInt64(out var ms) ? ms : v.GetDouble(),
        JsonValueKind.String when type == FrameFieldType.Time => Epoch(v),
        JsonValueKind.String => v.GetString(),
        _ => v.GetRawText(),
    };

    private static object? Epoch(JsonElement v) =>
        v.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
            ? t.ToUnixTimeMilliseconds() : null;
}
