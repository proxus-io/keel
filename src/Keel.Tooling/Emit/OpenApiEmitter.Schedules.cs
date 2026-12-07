using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Scheduled reports and subscriptions (<c>/api/schedules</c>) and the notification center (<c>/api/notifications</c>).</summary>
public static partial class OpenApiEmitter
{
    private static void SchedulePaths(Utf8JsonWriter w)
    {
        const string tag = "Schedules";
        const string runAs = " Schedules run as their OWNER with the owner's CURRENT roles (a deactivated owner or a lost permission pauses the schedule); every recipient gets the report produced with their own permissions. 404 unless Keel:Schedules:Enabled and the user directory are on; writes are refused under view-as.";
        Simple(w, "/api/schedules/info", "get", "scheduleInfo", "Whether the caller may create schedules (Keel.$schedules), administer the tenant's, whether e-mail is configured, the default (anchor) zone, the recipient limit and the work calendars.", tag, "ScheduleInfo");

        w.WriteStartObject("/api/schedules");
        w.WriteStartObject("get");
        Operation(w, "listSchedules", "The caller's schedules ('scope=mine', default) or — administrators — all of the tenant's ('scope=tenant')." + runAs, tag);
        w.WriteStartArray("parameters");
        Parameter(w, "scope", "query", "string", required: false);
        w.WriteEndArray();
        Responses(w, ("200", "ScheduleList", "The schedules."), ("403", "ProblemDetails", "scope=tenant without administration rights."));
        w.WriteEndObject();
        w.WriteStartObject("post");
        Operation(w, "createSchedule", "Creates a schedule owned by the caller. The source is probed with the caller's permissions (one only schedules what one can read); a missing zone is the caller's anchor zone. Audited as Keel.Schedule." + runAs, tag);
        Body(w, "ScheduleInput");
        Responses(w, ("201", "Schedule", "Created."), ("400", "ProblemDetails", "Invalid input (field: name, recurrence.*, recipients, source.*)."), ("403", "ProblemDetails", "No Keel.$schedules capability or source not readable."));
        w.WriteEndObject();
        w.WriteEndObject();

        Simple(w, "/api/schedules/next-runs", "post", "scheduleNextRuns", "The next five run times of a recurrence body ({\"recurrence\":{..}}) in its zone (default: the caller's anchor zone).", tag, "ScheduleNextRuns", "ScheduleRecurrenceBody");

        w.WriteStartObject("/api/schedules/{id}");
        foreach (var method in new[] { "get", "put", "delete" })
        {
            w.WriteStartObject(method);
            Operation(w, method + "Schedule", method switch
            {
                "get" => "One schedule (own, or any of the tenant's for administrators).",
                "put" => "Replaces a schedule of the caller (If-Match: \"version\" ⇒ 409 code 'concurrency' when stale). The source is probed again. Audited.",
                _ => "Deletes a schedule (owner or administrator). Audited.",
            }, tag);
            w.WriteStartArray("parameters");
            Parameter(w, "id", "path", "string", required: true, format: "uuid");
            w.WriteEndArray();
            if (method == "put") Body(w, "ScheduleInput");
            if (method == "delete") Responses(w, ("204", null, "Deleted."), ("404", "ProblemDetails", "Not found."));
            else Responses(w, ("200", "Schedule", "The schedule."), ("404", "ProblemDetails", "Not found."), ("409", "ProblemDetails", "Changed since that version."));
            w.WriteEndObject();
        }
        w.WriteEndObject();

        foreach (var (verb, summary, schema) in new[]
        {
            ("run", "Runs the schedule now (owner or administrator), as its owner, and returns the outcome; the regular cadence is unchanged. Audited.", "ScheduleRunResult"),
            ("pause", "Pauses the schedule.", "Schedule"),
            ("resume", "Resumes a paused schedule (clears the pause reason; the next run is computed from now).", "Schedule"),
        })
        {
            w.WriteStartObject($"/api/schedules/{{id}}/{verb}");
            w.WriteStartObject("post");
            Operation(w, verb + "Schedule", summary + runAs, tag);
            w.WriteStartArray("parameters");
            Parameter(w, "id", "path", "string", required: true, format: "uuid");
            w.WriteEndArray();
            Responses(w, ("200", schema, "Done."), ("403", "ProblemDetails", "Not allowed."), ("404", "ProblemDetails", "Not found."));
            w.WriteEndObject();
            w.WriteEndObject();
        }

        const string ntag = "Notifications";
        w.WriteStartObject("/api/notifications");
        w.WriteStartObject("get");
        Operation(w, "listNotifications", "The caller's notification center, newest first (keyset 'cursor' from 'next'), with the unread count. Report files download via GET /api/files/{file.id} until they expire.", ntag);
        w.WriteStartArray("parameters");
        Parameter(w, "take", "query", "integer", required: false);
        Parameter(w, "cursor", "query", "string", required: false);
        Parameter(w, "unread", "query", "boolean", required: false);
        w.WriteEndArray();
        Responses(w, ("200", "NotificationList", "The entries."));
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteStartObject("/api/notifications/read");
        w.WriteStartObject("post");
        Operation(w, "readNotifications", "Marks entries read: {\"ids\":[..]} or {\"all\":true}.", ntag);
        Body(w, "NotificationReadInput");
        Responses(w, ("204", null, "Marked."));
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteStartObject("/api/notifications/{id}");
        w.WriteStartObject("delete");
        Operation(w, "deleteNotification", "Deletes one of the caller's entries.", ntag);
        w.WriteStartArray("parameters");
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        Responses(w, ("204", null, "Deleted."), ("404", "ProblemDetails", "Not found."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void Simple(Utf8JsonWriter w, string path, string method, string id, string summary, string tag, string response, string? body = null)
    {
        w.WriteStartObject(path);
        w.WriteStartObject(method);
        Operation(w, id, summary, tag);
        if (body is not null) Body(w, body);
        Responses(w, ("200", response, "OK."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void ScheduleSchemas(Utf8JsonWriter w)
    {
        const string time = "{\"type\":[\"string\",\"null\"],\"format\":\"date-time\"}";
        Schema(w, "ScheduleRecurrence", """{"type":"object","additionalProperties":false,"required":["type"],"description":"Wall-clock recurrence in an IANA zone: a skipped local time (DST gap) runs at the next valid time, a repeated one (overlap) at the earlier instant. productionDay / shiftEnd follow a work calendar.","properties":{"type":{"enum":["daily","weekdays","weekly","monthly","interval","productionDay","shiftEnd"]},"time":{"type":"string","pattern":"^[0-2][0-9]:[0-5][0-9]$"},"days":{"type":"array","maxItems":7,"items":{"enum":["mon","tue","wed","thu","fri","sat","sun"]}},"day":{"type":"integer","minimum":1,"maximum":31,"description":"Monthly: day of month (clamped to the month's last day)."},"minutes":{"type":"integer","minimum":5,"maximum":1440},"timeZone":{"type":["string","null"]},"calendar":{"type":["string","null"]},"shift":{"type":["string","null"]},"workingDaysOnly":{"type":"boolean"}}}""");
        Schema(w, "ScheduleRecurrenceBody", """{"type":"object","required":["recurrence"],"properties":{"recurrence":{"$ref":"#/components/schemas/ScheduleRecurrence"}}}""");
        Schema(w, "ScheduleSource", """{"type":"object","required":["type"],"description":"export (report: entity + list query, CSV/XLSX), dashboard (report: KPI snapshot of a code dashboard Module.Name or the stat widgets of a runtime dashboard uuid), alarms (digest report or subscription), objectSet (subscription: membership changes), watch (subscription: state transitions of watched objects).","properties":{"type":{"enum":["export","dashboard","alarms","objectSet","watch"]},"entity":{"type":"string"},"query":{"type":"object"},"label":{"type":"string"},"dashboard":{"type":"string"},"minSeverity":{"enum":["info","warning","critical"]},"scopeEntity":{"type":"string"},"scope":{"type":"string","format":"uuid"},"set":{"type":"string"},"ids":{"type":"array","maxItems":50,"items":{"type":"string","format":"uuid"}},"filter":{"type":"object"}}}""");
        Schema(w, "ScheduleInput", """{"type":"object","additionalProperties":false,"required":["kind","name","source","recurrence"],"properties":{"kind":{"enum":["report","subscription"]},"name":{"type":"string","maxLength":200},"source":{"$ref":"#/components/schemas/ScheduleSource"},"format":{"enum":["csv","xlsx","html"]},"recurrence":{"$ref":"#/components/schemas/ScheduleRecurrence"},"recipients":{"type":"array","items":{"type":"string","format":"uuid"},"description":"Further users (reports only); each gets the report with their own permissions."},"email":{"type":"boolean"},"enabled":{"type":"boolean"}}}""");
        Schema(w, "Schedule", "{\"type\":\"object\",\"required\":[\"id\",\"version\",\"kind\",\"name\",\"ownerId\",\"enabled\",\"source\",\"recurrence\"],\"properties\":{\"id\":{\"type\":\"string\",\"format\":\"uuid\"},\"version\":{\"type\":\"integer\"},\"kind\":{\"enum\":[\"report\",\"subscription\"]},\"name\":{\"type\":\"string\"},\"ownerId\":{\"type\":\"string\",\"format\":\"uuid\"},\"ownerName\":{\"type\":\"string\"},\"enabled\":{\"type\":\"boolean\"},\"pausedReason\":{\"type\":[\"string\",\"null\"],\"description\":\"manual, forbidden, inactive or failures.\"},\"source\":{\"$ref\":\"#/components/schemas/ScheduleSource\"},\"format\":{\"type\":\"string\"},\"recurrence\":{\"$ref\":\"#/components/schemas/ScheduleRecurrence\"},\"recipients\":{\"type\":\"array\",\"items\":{\"type\":\"string\",\"format\":\"uuid\"}},\"email\":{\"type\":\"boolean\"},\"nextRunAt\":" + time + ",\"lastRunAt\":" + time + ",\"lastStatus\":{\"type\":[\"string\",\"null\"]},\"lastMessage\":{\"type\":[\"string\",\"null\"]},\"createdAt\":" + time + ",\"updatedAt\":" + time + ",\"canEdit\":{\"type\":\"boolean\"}}}");
        Schema(w, "ScheduleList", """{"type":"object","required":["items"],"properties":{"items":{"type":"array","items":{"$ref":"#/components/schemas/Schedule"}}}}""");
        Schema(w, "ScheduleInfo", """{"type":"object","required":["canCreate","canAdmin","mail","timeZone","maxRecipients","calendars"],"properties":{"canCreate":{"type":"boolean"},"canAdmin":{"type":"boolean"},"mail":{"type":"boolean"},"timeZone":{"type":"string"},"maxRecipients":{"type":"integer"},"calendars":{"type":"array","items":{"type":"string"}}}}""");
        Schema(w, "ScheduleNextRuns", """{"type":"object","required":["timeZone","runs"],"properties":{"timeZone":{"type":"string"},"runs":{"type":"array","items":{"type":"string","format":"date-time"}}}}""");
        Schema(w, "ScheduleRunResult", """{"type":"object","required":["status","notifications"],"properties":{"status":{"enum":["ok","empty","failed","skipped","paused"]},"message":{"type":["string","null"]},"notifications":{"type":"integer"}}}""");
        Schema(w, "Notification", "{\"type\":\"object\",\"required\":[\"id\",\"kind\",\"title\",\"body\",\"createdAt\"],\"properties\":{\"id\":{\"type\":\"string\",\"format\":\"uuid\"},\"kind\":{\"type\":\"string\"},\"title\":{\"type\":\"string\"},\"body\":{\"type\":\"string\"},\"createdAt\":{\"type\":\"string\",\"format\":\"date-time\"},\"readAt\":" + time + ",\"scheduleId\":{\"type\":[\"string\",\"null\"],\"format\":\"uuid\"},\"file\":{\"type\":[\"object\",\"null\"],\"properties\":{\"id\":{\"type\":\"string\",\"format\":\"uuid\"},\"fileName\":{\"type\":\"string\"},\"size\":{\"type\":\"integer\"},\"contentType\":{\"type\":\"string\"},\"expiresAt\":{\"type\":\"string\",\"format\":\"date-time\"}}},\"link\":{\"type\":[\"object\",\"null\"],\"properties\":{\"entity\":{\"type\":\"string\"},\"id\":{\"type\":\"string\",\"format\":\"uuid\"}}}}}");
        Schema(w, "NotificationList", """{"type":"object","required":["items","unread"],"properties":{"items":{"type":"array","items":{"$ref":"#/components/schemas/Notification"}},"unread":{"type":"integer"},"next":{"type":["string","null"]}}}""");
        Schema(w, "NotificationReadInput", """{"type":"object","properties":{"ids":{"type":"array","maxItems":100,"items":{"type":"string","format":"uuid"}},"all":{"type":"boolean"}}}""");
    }
}
