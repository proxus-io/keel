using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Time;

namespace Keel.Runtime.Dashboards.Query;

/// <summary>
/// One call of a regular query API that answers a widget query (run in process as the viewer). <see cref="Key"/> identifies identical
/// calls of a batch (deduplicated).
/// </summary>
public sealed record InnerCall(string Method, string Path, string? EntityId, Guid? ObjectId, string? Query, byte[]? Body)
{
    public string Key => Method + " " + Path + "?" + Query + "\n" + (Body is null ? "" : Encoding.UTF8.GetString(Body));
}

/// <summary>How a query anchors its zone: a pinned IANA zone (<c>timeZone</c>) or a zone mode (business, viewer, tenant, utc).</summary>
public sealed record ZoneArgs(string? TimeZone, string? ZoneMode)
{
    /// <summary>The query-API arguments of a dashboard zone (<c>business</c> when omitted).</summary>
    public static ZoneArgs Of(string? zone) => zone switch
    {
        null or "business" => new(null, "business"),
        "viewer" or "tenant" or "utc" => new(null, zone),
        _ => new(zone, null),
    };
}

/// <summary>
/// Builds the regular API call of each widget query source: <c>entity</c> → <c>POST /api/data/{entity}/query</c> (rows, groups or totals),
/// <c>telemetry</c> → <c>POST /api/telemetry/{entity}/series</c>, <c>latest</c> → <c>POST /api/series/latest</c>, <c>objectSeries</c> →
/// <c>POST /api/data/{entity}/{id}/series/query</c>, <c>alarms</c> → <c>GET /api/alarms</c>. Variables are substituted
/// (<see cref="DashboardParams"/>), the time range becomes the API's range (series <c>from</c>/<c>to</c>, telemetry list <c>from</c>/<c>to</c>,
/// or a half-open restriction on <c>timeField</c>).
/// </summary>
public static class DashboardInnerCalls
{
    public static InnerCall Entity(WidgetQuery q, EntityDescriptor entity, ModelRegistry registry, DashboardRange range, ZoneArgs zone,
        DashboardParams.ValueSource values, bool totalsOnly = false)
    {
        ArgumentNullException.ThrowIfNull(q);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(zone);
        var body = Json(w =>
        {
            w.WriteStartObject();
            WriteFilter(w, q.Filter, q.TimeField is null ? null : (q.TimeField, range), entity, registry, values);
            var grouped = q.GroupBy is not null || q.Aggregates.Count > 0;
            if (grouped)
            {
                if (q.GroupBy is { } g && !totalsOnly) w.WriteString("groupBy", g);
                w.WriteStartArray("aggregates");
                var any = false;
                foreach (var a in q.Aggregates)
                {
                    if (a.Field is null) continue; // count: every group carries it
                    Aggregate(w, a.Field, a.Fn);
                    any = true;
                }
                // Totals of count only: the list API needs one aggregate to answer with groups.
                if (!any && CountField(entity) is { } f) Aggregate(w, f, "count");
                w.WriteEndArray();
            }
            else
            {
                if (q.Select is { } select)
                {
                    w.WriteStartArray("select");
                    foreach (var s in select) w.WriteStringValue(s);
                    w.WriteEndArray();
                }
                w.WriteNumber("take", Math.Clamp(q.Take ?? DashboardQueryLimits.DefaultRows, 1, DashboardQueryLimits.MaxRows));
            }
            if (q.Sort.Count > 0 && !(grouped && (q.GroupBy is null || totalsOnly)))
            {
                w.WriteStartArray("sort");
                foreach (var s in q.Sort)
                {
                    w.WriteStartObject();
                    w.WriteString("field", s.Field);
                    if (s.Desc) w.WriteBoolean("desc", true);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            if (entity.Kind == EntityKind.Telemetry)
            {
                w.WriteString("from", Iso(range.From));
                w.WriteString("to", Iso(range.To));
            }
            WriteZone(w, zone, telemetrySeries: false);
            w.WriteEndObject();
        });
        return new InnerCall("POST", $"/api/data/{entity.Id}/query", entity.Id, null, null, body);
    }

    /// <summary>The member counted for count-only totals: the key, else the telemetry time member.</summary>
    public static string? CountField(EntityDescriptor entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return entity.Key?.Name ?? (entity.TimeIndex >= 0 ? entity.Members[entity.TimeIndex].Name : null);
    }

    public static InnerCall Telemetry(WidgetQuery q, EntityDescriptor entity, ModelRegistry registry, DashboardRange range, ZoneArgs zone,
        int? width, DashboardParams.ValueSource values)
    {
        ArgumentNullException.ThrowIfNull(q);
        ArgumentNullException.ThrowIfNull(entity);
        var body = Json(w =>
        {
            w.WriteStartObject();
            WriteSeriesCommon(w, q, range, zone, width);
            if (q.SplitBy is { } split) w.WriteString("splitBy", split);
            if (q.Top is { } top) w.WriteNumber("top", top);
            WriteFilter(w, q.Filter, null, entity, registry, values);
            w.WriteEndObject();
        });
        return new InnerCall("POST", $"/api/telemetry/{entity.Id}/series", entity.Id, null, null, body);
    }

    public static InnerCall ObjectSeries(WidgetQuery q, EntityDescriptor entity, Guid id, DashboardRange range, ZoneArgs zone, int? width)
    {
        ArgumentNullException.ThrowIfNull(q);
        ArgumentNullException.ThrowIfNull(entity);
        var body = Json(w =>
        {
            w.WriteStartObject();
            WriteSeriesCommon(w, q, range, zone, width);
            w.WriteEndObject();
        });
        return new InnerCall("POST", $"/api/data/{entity.Id}/{id:D}/series/query", entity.Id, id, null, body);
    }

    public static InnerCall Latest(WidgetQuery q, EntityDescriptor entity, IReadOnlyList<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(q);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(ids);
        var body = Json(w =>
        {
            w.WriteStartObject();
            w.WriteString("entity", entity.Id);
            w.WriteStartArray("ids");
            foreach (var id in ids) w.WriteStringValue(id);
            w.WriteEndArray();
            if (q.SeriesNames is { } names)
            {
                w.WriteStartArray("series");
                foreach (var n in names) w.WriteStringValue(n);
                w.WriteEndArray();
            }
            if (q.Within is { } within) w.WriteString("within", within);
            w.WriteEndObject();
        });
        return new InnerCall("POST", "/api/series/latest", null, null, null, body);
    }

    /// <summary>The alarm list: state (default open), severities at or above the minimum, the scope entity and one scope id (several ids
    /// are filtered from a larger page by the caller).</summary>
    public static InnerCall Alarms(WidgetQuery q, IReadOnlyList<Guid>? ids)
    {
        ArgumentNullException.ThrowIfNull(q);
        var query = new StringBuilder();
        void Add(string name, string value) =>
            query.Append(query.Length == 0 ? "?" : "&").Append(name).Append('=').Append(Uri.EscapeDataString(value));
        switch (q.State)
        {
            case "active": Add("state", "active,acknowledged"); break;
            case "unacknowledged": Add("state", "active,cleared"); break;
            case "all": break;
            default: Add("state", "open"); break;
        }
        if (q.MinSeverity is "warning") Add("severity", "warning,critical");
        else if (q.MinSeverity is "critical") Add("severity", "critical");
        if (q.Entity is { } e) Add("scopeEntity", e);
        if (ids is { Count: 1 }) Add("scope", ids[0].ToString("D"));
        var take = q.Take ?? DashboardQueryLimits.DefaultAlarms;
        Add("take", (ids is { Count: > 1 } ? DashboardQueryLimits.MaxAlarms : take).ToString(CultureInfo.InvariantCulture));
        return new InnerCall("GET", "/api/alarms", null, null, query.ToString(), null);
    }

    private static void WriteSeriesCommon(Utf8JsonWriter w, WidgetQuery q, DashboardRange range, ZoneArgs zone, int? width)
    {
        w.WriteString("from", Iso(range.From));
        w.WriteString("to", Iso(range.To));
        if (q.Bucket is { } bucket && bucket != "auto") w.WriteString("bucket", bucket);
        w.WriteNumber("points", Points(width));
        w.WriteStartArray("series");
        foreach (var s in q.Series) Aggregate(w, s.Field!, s.Fn);
        w.WriteEndArray();
        WriteZone(w, zone, telemetrySeries: true);
    }

    /// <summary>Target bucket count of an automatic bucket: the widget width (≈ one point per pixel, at most 5000).</summary>
    public static int Points(int? width) =>
        Math.Clamp(width ?? DashboardQueryLimits.DefaultPoints, Keel.Runtime.Telemetry.SeriesRequest.MinPoints, DashboardQueryLimits.MaxPoints);

    private static void WriteZone(Utf8JsonWriter w, ZoneArgs zone, bool telemetrySeries)
    {
        if (zone.TimeZone is { } tz) w.WriteString("timeZone", tz);
        else if (zone.ZoneMode is { } mode && (telemetrySeries || mode != "business")) w.WriteString("zoneMode", mode);
    }

    private static void Aggregate(Utf8JsonWriter w, string field, string fn)
    {
        w.WriteStartObject();
        w.WriteString("field", field);
        w.WriteString("fn", fn);
        w.WriteEndObject();
    }

    /// <summary>The filter with variables substituted, AND the half-open time restriction <c>[from, to)</c> on <c>timeField</c>.</summary>
    private static void WriteFilter(Utf8JsonWriter w, JsonElement? filter, (string Field, DashboardRange Range)? time, EntityDescriptor entity,
        ModelRegistry registry, DashboardParams.ValueSource values)
    {
        if (filter is null && time is null) return;
        w.WritePropertyName("filter");
        if (time is null)
        {
            DashboardParams.Write(w, filter!.Value, entity, registry, values);
            return;
        }
        w.WriteStartObject();
        w.WriteStartArray("and");
        if (filter is { } f) DashboardParams.Write(w, f, entity, registry, values);
        var (field, range) = time.Value;
        var (_, leaf) = DashboardParams.Resolve(entity, field, registry);
        if (leaf?.DataType == DataType.Date && KeelTimeZones.Find(range.Zone) is { } zone)
        {
            // Dates: the local days the range touches (an end at local midnight excludes that day).
            var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(range.From, zone).DateTime);
            var endLocal = TimeZoneInfo.ConvertTime(range.To, zone).DateTime;
            var end = DateOnly.FromDateTime(endLocal);
            if (endLocal.TimeOfDay != TimeSpan.Zero) end = end.AddDays(1);
            Compare(w, field, "ge", first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Compare(w, field, "lt", end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
        else
        {
            Compare(w, field, "ge", Iso(range.From));
            Compare(w, field, "lt", Iso(range.To));
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void Compare(Utf8JsonWriter w, string field, string op, string value)
    {
        w.WriteStartObject();
        w.WriteString("field", field);
        w.WriteString("op", op);
        w.WriteString("value", value);
        w.WriteEndObject();
    }

    public static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private static byte[] Json(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer)) write(w);
        return buffer.WrittenSpan.ToArray();
    }
}
