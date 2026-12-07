using System.Globalization;
using System.Text.Json;
using Keel.AspNetCore.BusinessTime;
using Keel.Runtime;
using Keel.Runtime.Query;
using Keel.Runtime.Time;
using Microsoft.AspNetCore.Builder;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Business time of one object (README "Business time zones and work calendars"):
/// <list type="bullet">
/// <item><c>GET /api/data/{entityId}/{id}/business-time?at=</c>: zone, calendar, local time, production day and current shift at
/// <c>at</c> (default now). The object must be readable (404 otherwise); an unreadable hop or zone falls back to the organization zone.</item>
/// <item><c>POST /api/data/{entityId}/{id}/business-time</c> <c>{"op":"productionDate|shiftAt|shiftsBetween|isWorkingDay","at"?,"from"?,
/// "to"?,"date"?}</c>: one answer (shiftsBetween at most 62 days).</item>
/// </list>
/// </summary>
internal static class BusinessTimeEndpoints
{
    public const int MaxRangeDays = 62;

    public static void Map(Microsoft.AspNetCore.Routing.RouteGroupBuilder api)
    {
        api.MapGet("/data/{entityId}/{id}/business-time", KeelHandler.Wrap("businessTime", GetAsync));
        api.MapPost("/data/{entityId}/{id}/business-time", KeelHandler.Wrap("businessTime.op", PostAsync));
        CalendarEndpoints.Map(api);
    }

    public static async Task GetAsync(KeelCall call)
    {
        var entity = call.Entity();
        var id = call.ObjectId();
        var at = call.Http.Request.Query["at"] is { Count: 1 } a ? Instant(a.ToString(), "at") : call.Context.NowUtc;
        var of = await ResolveAsync(call, entity, id);
        await using var response = new JsonResponse();
        Write(response.Writer, of, at, summary: true, op: null);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task PostAsync(KeelCall call)
    {
        var entity = call.Entity();
        var id = call.ObjectId();
        string op;
        DateTimeOffset? at = null, from = null, to = null;
        DateOnly? date = null;
        using (var buffer = await call.ReadBodyAsync())
        using (var doc = JsonDocument.Parse(buffer.WrittenMemory, new JsonDocumentOptions { MaxDepth = 4 }))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new KeelQueryException("Expected an object.");
            op = "";
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                var text = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : throw new KeelQueryException($"'{Short(p.Name)}' must be a string.");
                switch (p.Name)
                {
                    case "op": op = text; break;
                    case "at": at = Instant(text, "at"); break;
                    case "from": from = Instant(text, "from"); break;
                    case "to": to = Instant(text, "to"); break;
                    case "date":
                        date = DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                            && d.Year is >= MinYear and <= MaxYear ? d
                            : throw new KeelQueryException($"'date' must be yyyy-MM-dd between the years {MinYear} and {MaxYear}.") { Field = "date" };
                        break;
                    default: throw new KeelQueryException($"Unknown property '{Short(p.Name)}'.");
                }
            }
        }
        if (op is not ("now" or "productionDate" or "shiftAt" or "shiftsBetween" or "isWorkingDay"))
            throw new KeelQueryException("'op' must be now, productionDate, shiftAt, shiftsBetween or isWorkingDay.") { Field = "op" };
        if (op == "shiftsBetween" && (from is null || to is null || to <= from || (to.Value - from.Value).TotalDays > MaxRangeDays))
            throw new KeelQueryException($"shiftsBetween needs 'from' < 'to' within {MaxRangeDays} days.");
        if (op == "isWorkingDay" && date is null) throw new KeelQueryException("isWorkingDay needs 'date'.") { Field = "date" };
        var of = await ResolveAsync(call, entity, id);
        await using var response = new JsonResponse();
        Write(response.Writer, of, at ?? call.Context.NowUtc, summary: op == "now", op: op, from, to, date);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    internal static Task<BusinessTimeOf> ResolveAsync(KeelCall call, Keel.Metadata.EntityDescriptor entity, Guid id) =>
        call.Runtime.BusinessTime.ResolveForCallerAsync(entity, id, call.Permissions, call.Context, call.Time.TenantZone, call.Aborted);

    /// <summary>The answer object (also the MCP <c>keel_calendar</c> result).</summary>
    internal static void Write(Utf8JsonWriter w, BusinessTimeOf of, DateTimeOffset at, bool summary, string? op, DateTimeOffset? from = null,
        DateTimeOffset? to = null, DateOnly? date = null)
    {
        var clock = of.Clock;
        w.WriteStartObject();
        w.WriteString("timeZone", of.ZoneId);
        w.WriteString("zoneSource", of.FromObject ? "object" : "tenant");
        if (of.CalendarName is { } calendar) w.WriteString("calendar", calendar); else w.WriteNull("calendar");
        if (summary || op is "productionDate" or "shiftAt")
        {
            w.WriteString("at", Iso(at));
            var local = TimeZoneInfo.ConvertTime(at, of.Zone);
            w.WriteString("local", local.DateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
            w.WriteNumber("offsetMinutes", (int)local.Offset.TotalMinutes);
        }
        if (summary || op == "productionDate")
        {
            var day = clock.ProductionDate(at);
            var (start, end) = clock.ProductionDay(day);
            w.WriteString("productionDate", Date(day));
            w.WriteStartObject("productionDay");
            w.WriteString("start", Iso(start));
            w.WriteString("end", Iso(end));
            w.WriteEndObject();
        }
        if (summary || op == "shiftAt") WriteShift(w, "shift", clock.ShiftAt(at));
        if (summary)
        {
            var day = clock.ProductionDate(at);
            w.WriteBoolean("workingDay", clock.IsWorkingDay(day));
            if (clock.Calendar.HolidayOn(day) is { } h) w.WriteString("holiday", h.Name); else w.WriteNull("holiday");
        }
        if (op == "shiftsBetween")
        {
            var shifts = clock.ShiftsBetween(from!.Value, to!.Value, BusinessClock.MaxShifts, out var truncated);
            w.WriteStartArray("shifts");
            foreach (var s in shifts) WriteShift(w, null, s);
            w.WriteEndArray();
            w.WriteBoolean("truncated", truncated);
        }
        if (op == "isWorkingDay")
        {
            w.WriteString("date", Date(date!.Value));
            w.WriteBoolean("workingDay", clock.IsWorkingDay(date.Value));
            if (clock.Calendar.HolidayOn(date.Value) is { } h) w.WriteString("holiday", h.Name); else w.WriteNull("holiday");
        }
        w.WriteEndObject();
    }

    private static void WriteShift(Utf8JsonWriter w, string? name, ShiftOccurrence? shift)
    {
        if (shift is not { } s)
        {
            if (name is not null) w.WriteNull(name);
            return;
        }
        if (name is null) w.WriteStartObject(); else w.WriteStartObject(name);
        w.WriteString("name", s.Name);
        w.WriteString("start", Iso(s.Start));
        w.WriteString("end", Iso(s.End));
        w.WriteString("productionDate", Date(s.ProductionDate));
        w.WriteEndObject();
    }

    /// <summary>Instants and dates are accepted in years <see cref="MinYear"/>..<see cref="MaxYear"/> (calendar arithmetic near the ends of
    /// the representable range would overflow).</summary>
    public const int MinYear = 1900, MaxYear = 2200;

    internal static DateTimeOffset Instant(string text, string field)
    {
        if (!OperandConverter.TryParseDateTime(text, out var value))
            throw new KeelQueryException($"'{field}' must be an ISO-8601 date-time.") { Field = field };
        var utc = value.ToUniversalTime();
        return utc.Year is >= MinYear and <= MaxYear ? utc
            : throw new KeelQueryException($"'{field}' must be between the years {MinYear} and {MaxYear}.") { Field = field };
    }

    private static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    private static string Date(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Short(string name) => name.Length > 64 ? name[..64] : name;
}
