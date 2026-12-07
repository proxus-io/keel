using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Alarms (<c>/api/alarms*</c>; 404 unless the model declares [Alarm] rules and Keel:Alarms is on).</summary>
public static partial class OpenApiEmitter
{
    private static void AlarmPaths(Utf8JsonWriter w)
    {
        const string tag = "Alarms";
        w.WriteStartObject("/api/alarms");
        w.WriteStartObject("get");
        Operation(w, "listAlarms",
            "The caller's visible alarms, most recently raised first (keyset paged). An alarm is visible when no role hides its rule and the "
            + "caller can read its scope object (and, for telemetry rules, the watched member). 404 when Keel:Alarms is off.", tag);
        w.WriteStartArray("parameters");
        Parameter(w, "state", "query", "string", required: false);
        Parameter(w, "severity", "query", "string", required: false);
        Parameter(w, "rule", "query", "string", required: false);
        Parameter(w, "scopeEntity", "query", "string", required: false);
        Parameter(w, "scope", "query", "string", required: false, format: "uuid");
        Parameter(w, "shelved", "query", "boolean", required: false);
        Parameter(w, "take", "query", "integer", required: false);
        Parameter(w, "cursor", "query", "string", required: false);
        w.WriteEndArray();
        Responses(w, ("200", "AlarmPage", "A page of alarms (state: comma separated active, acknowledged, cleared, closed or open)."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/alarms/summary");
        w.WriteStartObject("get");
        Operation(w, "alarmSummary", "Counts of the caller's open alarms and the newest ones (notification center).", tag);
        Responses(w, ("200", "AlarmSummary", "The summary."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/alarms/seen");
        w.WriteStartObject("post");
        Operation(w, "markAlarmsSeen", "Marks every alarm raised so far as read for the caller.", tag);
        Responses(w, ("204", null, "Marked."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/alarms/{id}");
        w.WriteStartArray("parameters");
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        w.WriteStartObject("get");
        Operation(w, "getAlarm", "One alarm with its timeline (404 for unknown and invisible alarms alike).", tag);
        Responses(w, ("200", "AlarmDetail", "The alarm."));
        w.WriteEndObject();
        w.WriteEndObject();

        foreach (var (verb, summary) in new[]
        {
            ("ack", "Acknowledges the alarm (an active alarm stays open, a cleared one closes); optional comment."),
            ("shelve", "Shelves the alarm for 'minutes' (1..Keel:Alarms:MaxShelveMinutes); shelved alarms leave the badge and toasts."),
            ("unshelve", "Ends the shelving early (409 keel.alarms.notShelved when it is not shelved)."),
            ("comment", "Adds a comment to the timeline."),
        })
        {
            w.WriteStartObject($"/api/alarms/{{id}}/{verb}");
            w.WriteStartArray("parameters");
            Parameter(w, "id", "path", "string", required: true, format: "uuid");
            w.WriteEndArray();
            w.WriteStartObject("post");
            Operation(w, verb + "Alarm", summary + " Needs AllowAlarms or a role of the rule (403 keel.forbidden.alarms); audited as Keel.Alarm.", tag);
            Body(w, "AlarmCommand");
            Responses(w, ("200", "AlarmDetail", "The alarm after the command."), ("409", "ProblemDetails", "Not allowed in the alarm's state (keel.alarms.closed)."));
            w.WriteEndObject();
            w.WriteEndObject();
        }
    }

    internal static void AlarmSchemas(Utf8JsonWriter w)
    {
        Schema(w, "Alarm", """{"type":"object","required":["id","rule","caption","entity","scopeEntity","scopeId","scopeName","severity","state","condition","message","value","raisedAt","lastRaisedAt","clearedAt","acknowledgedAt","closedAt","shelvedUntil","shelved","occurrences","canHandle","version"],"properties":{"id":{"type":"string","format":"uuid"},"rule":{"type":"string"},"caption":{"type":"string"},"entity":{"type":"string"},"scopeEntity":{"type":"string"},"scopeId":{"type":"string","format":"uuid"},"scopeName":{"type":["string","null"]},"severity":{"type":"string","enum":["info","warning","critical"]},"state":{"type":"string","enum":["active","acknowledged","cleared","closed"]},"condition":{"type":"string","enum":["above","below","outsideRange","rateOfChange","noData","criteria"]},"message":{"type":"string"},"value":{"type":["number","null"]},"raisedAt":{"type":"string","format":"date-time"},"lastRaisedAt":{"type":"string","format":"date-time"},"clearedAt":{"type":["string","null"],"format":"date-time"},"acknowledgedAt":{"type":["string","null"],"format":"date-time"},"closedAt":{"type":["string","null"],"format":"date-time"},"shelvedUntil":{"type":["string","null"],"format":"date-time"},"shelved":{"type":"boolean"},"occurrences":{"type":"integer"},"canHandle":{"type":"boolean"},"version":{"type":"string"}}}""");
        Schema(w, "AlarmPage", """{"type":"object","required":["items","next"],"properties":{"items":{"type":"array","items":{"$ref":"#/components/schemas/Alarm"}},"next":{"type":["string","null"]}}}""");
        Schema(w, "AlarmSummary", """{"type":"object","required":["open","active","unacknowledged","critical","unread","shelved","truncated","canHandle","seenAt","items"],"properties":{"open":{"type":"integer"},"active":{"type":"integer"},"unacknowledged":{"type":"integer"},"critical":{"type":"integer"},"unread":{"type":"integer"},"shelved":{"type":"integer"},"truncated":{"type":"boolean"},"canHandle":{"type":"boolean"},"seenAt":{"type":["string","null"],"format":"date-time"},"items":{"type":"array","items":{"$ref":"#/components/schemas/Alarm"}}}}""");
        Schema(w, "AlarmEvent", """{"type":"object","required":["id","at","kind","user","comment","value","shelvedUntil"],"properties":{"id":{"type":"string","format":"uuid"},"at":{"type":"string","format":"date-time"},"kind":{"type":"string","enum":["raise","ack","clear","shelve","unshelve","comment","close","reraise"]},"user":{"type":["string","null"]},"comment":{"type":["string","null"]},"value":{"type":["number","null"]},"shelvedUntil":{"type":["string","null"],"format":"date-time"}}}""");
        Schema(w, "AlarmDetail", """{"type":"object","required":["alarm","events"],"properties":{"alarm":{"$ref":"#/components/schemas/Alarm"},"events":{"type":"array","items":{"$ref":"#/components/schemas/AlarmEvent"}}}}""");
        Schema(w, "AlarmCommand", """{"type":"object","additionalProperties":false,"properties":{"comment":{"type":["string","null"],"maxLength":1000},"minutes":{"type":"integer","minimum":1}}}""");
    }
}
