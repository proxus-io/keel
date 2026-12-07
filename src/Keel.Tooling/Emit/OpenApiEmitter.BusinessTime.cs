using System.Text.Json;
using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>Business time (models with a business zone): <c>/api/data/{entityId}/{id}/business-time</c> per entity with a zone, and the
/// work calendars <c>/api/calendars</c>.</summary>
public static partial class OpenApiEmitter
{
    /// <summary>True when the model declares a business zone (the business-time and calendar routes are mapped only then).</summary>
    public static bool UsesBusinessTime(ModelRegistry registry) => registry.Entities.Any(e => e.BusinessZone is not null);

    private static void BusinessTimePaths(Utf8JsonWriter w, ModelRegistry registry)
    {
        if (!UsesBusinessTime(registry)) return;
        const string tag = "Business time";
        foreach (var e in registry.Entities.Where(e => e.Kind == EntityKind.Entity && e.BusinessZone is not null))
        {
            w.WriteStartObject($"/api/data/{e.Id}/{{id}}/business-time");
            w.WriteStartArray("parameters");
            Parameter(w, "id", "path", "string", required: true, format: "uuid");
            w.WriteEndArray();
            w.WriteStartObject("get");
            Operation(w, "businessTime" + Id(e), $"Site zone, work calendar, local time, production day and current shift of one {e.Caption} at 'at' " +
                "(query, ISO 8601; default now). The object must be readable (404); an unreadable site falls back to the organization zone.", tag);
            w.WriteStartArray("parameters");
            Parameter(w, "at", "query", "string", required: false, format: "date-time");
            w.WriteEndArray();
            Responses(w, ("200", "BusinessTime", "The business time."));
            w.WriteEndObject();
            w.WriteStartObject("post");
            Operation(w, "businessTimeOp" + Id(e), $"One calendar answer for a {e.Caption}: productionDate / shiftAt ('at'), shiftsBetween ('from'..'to', at " +
                "most 62 days), isWorkingDay ('date').", tag);
            Body(w, "BusinessTimeRequest");
            Responses(w, ("200", "BusinessTime", "The answer (fields of the operation)."));
            w.WriteEndObject();
            w.WriteEndObject();
        }
        w.WriteStartObject("/api/calendars");
        w.WriteStartObject("get");
        Operation(w, "calendars", "The organization's work calendars (every user may read them) and whether the caller may manage them.", tag);
        Responses(w, ("200", "WorkCalendarList", "Calendars by name."));
        w.WriteEndObject();
        w.WriteStartObject("post");
        Operation(w, "calendarCreate", "Creates a work calendar (permission to edit organization settings; audited).", tag);
        Body(w, "WorkCalendarInput");
        Responses(w, ("201", "WorkCalendar", "Created."), ("409", "ProblemDetails", "The name exists."));
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteStartObject("/api/calendars/{name}");
        w.WriteStartArray("parameters");
        Parameter(w, "name", "path", "string", required: true);
        w.WriteEndArray();
        w.WriteStartObject("get");
        Operation(w, "calendarGet", "One work calendar by name (ETag: its version).", tag);
        Responses(w, ("200", "WorkCalendar", "The calendar."));
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteStartObject("/api/calendars/{id}");
        w.WriteStartArray("parameters");
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        w.WriteStartObject("put");
        Operation(w, "calendarUpdate", "Replaces caption and definition (If-Match: the version; the name never changes).", tag);
        Body(w, "WorkCalendarInput");
        Responses(w, ("200", "WorkCalendar", "Updated."), ("409", "ProblemDetails", "Stale version."));
        w.WriteEndObject();
        w.WriteStartObject("delete");
        Operation(w, "calendarDelete", "Deletes a calendar (If-Match); objects naming it fall back to the default calendar.", tag);
        Responses(w, ("204", null, "Deleted."), ("409", "ProblemDetails", "Stale version."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void BusinessTimeSchemas(Utf8JsonWriter w)
    {
        Schema(w, "BusinessTimeRequest", """{"type":"object","additionalProperties":false,"required":["op"],"properties":{"op":{"enum":["now","productionDate","shiftAt","shiftsBetween","isWorkingDay"]},"at":{"type":"string","format":"date-time"},"from":{"type":"string","format":"date-time"},"to":{"type":"string","format":"date-time"},"date":{"type":"string","format":"date"}}}""");
        Schema(w, "ShiftOccurrence", """{"type":"object","required":["name","start","end","productionDate"],"properties":{"name":{"type":"string"},"start":{"type":"string","format":"date-time"},"end":{"type":"string","format":"date-time"},"productionDate":{"type":"string","format":"date"}}}""");
        Schema(w, "BusinessTime", """{"type":"object","required":["timeZone","zoneSource","calendar"],"properties":{"timeZone":{"type":"string"},"zoneSource":{"enum":["object","tenant"]},"calendar":{"type":["string","null"]},"at":{"type":"string","format":"date-time"},"local":{"type":"string","description":"Wall time at the site (yyyy-MM-ddTHH:mm:ss)."},"offsetMinutes":{"type":"integer"},"productionDate":{"type":"string","format":"date"},"productionDay":{"type":"object","properties":{"start":{"type":"string","format":"date-time"},"end":{"type":"string","format":"date-time"}}},"shift":{"oneOf":[{"$ref":"#/components/schemas/ShiftOccurrence"},{"type":"null"}]},"workingDay":{"type":"boolean"},"holiday":{"type":["string","null"]},"date":{"type":"string","format":"date"},"shifts":{"type":"array","items":{"$ref":"#/components/schemas/ShiftOccurrence"}},"truncated":{"type":"boolean"}}}""");
        Schema(w, "WorkCalendarDefinition", """{"type":"object","additionalProperties":false,"properties":{"productionDayStart":{"type":"string","pattern":"^\\d{2}:\\d{2}$","default":"00:00"},"workingDays":{"type":"array","items":{"enum":["mon","tue","wed","thu","fri","sat","sun"]}},"shifts":{"type":"array","maxItems":12,"items":{"type":"object","additionalProperties":false,"required":["name","start","end","days"],"properties":{"name":{"type":"string","maxLength":64},"caption":{"type":"string","maxLength":200},"start":{"type":"string"},"end":{"type":"string","description":"end <= start: crosses midnight."},"days":{"type":"array","items":{"enum":["mon","tue","wed","thu","fri","sat","sun"]},"description":"Weekdays the shift starts."}}}},"holidays":{"type":"array","maxItems":366,"items":{"type":"object","additionalProperties":false,"required":["date","name"],"properties":{"date":{"type":"string","format":"date"},"name":{"type":"string","maxLength":200},"yearly":{"type":"boolean"}}}}}}""");
        Schema(w, "WorkCalendarInput", """{"type":"object","required":["definition"],"properties":{"name":{"type":"string","pattern":"^[A-Za-z][A-Za-z0-9_-]{0,63}$","description":"Create only."},"caption":{"type":"string","maxLength":200},"definition":{"$ref":"#/components/schemas/WorkCalendarDefinition"}}}""");
        Schema(w, "WorkCalendar", """{"type":"object","required":["id","name","caption","version","updatedAt","definition"],"properties":{"id":{"type":"string","format":"uuid"},"name":{"type":"string"},"caption":{"type":"string"},"version":{"type":"integer"},"updatedAt":{"type":"string","format":"date-time"},"definition":{"$ref":"#/components/schemas/WorkCalendarDefinition"}}}""");
        Schema(w, "WorkCalendarList", """{"type":"object","required":["items","canManage"],"properties":{"items":{"type":"array","items":{"$ref":"#/components/schemas/WorkCalendar"}},"canManage":{"type":"boolean"}}}""");
    }
}
