using System.Text.Json;
using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>Bulk edit / delete path per bulk-editable entity (<c>POST /api/data/{entityId}/bulk</c>).</summary>
public static partial class OpenApiEmitter
{
    private static void BulkEntityPath(Utf8JsonWriter w, EntityDescriptor e, string tag)
    {
        w.WriteStartObject($"/api/data/{e.Id}/bulk");
        w.WriteStartObject("post");
        Operation(w, "bulk" + Id(e), $"Bulk edit or delete {e.Caption} rows (needs the $bulk capability): every row is written like a PATCH / " +
            "DELETE of the caller in one transaction (logic, permissions, validation, audit with the reason, events); rows the caller cannot " +
            "read are notFound, readable rows it cannot write are forbidden. allOrNothing rolls back when an attempted row fails.", tag);
        Body(w, "BulkRequest");
        Responses(w, ("200", "BulkResult", "Per-row outcome; status committed, rolledBack or preview (dryRun)."),
            ("429", "ProblemDetails", "Another bulk change of the caller is running (Retry-After)."),
            ("503", "ProblemDetails", "Keel:Bulk:MaxDurationSeconds exceeded; nothing was written."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void BulkSchemas(Utf8JsonWriter w)
    {
        Schema(w, "BulkRequest", """{"type":"object","additionalProperties":false,"properties":{"ids":{"type":"array","minItems":1,"items":{"type":"string","format":"uuid"}},"items":{"type":"array","minItems":1,"items":{"type":"object","additionalProperties":false,"required":["id"],"properties":{"id":{"type":"string","format":"uuid"},"version":{"type":["string","null"],"description":"The row's $version: a row changed since is reported as stale."}}}},"all":{"type":"boolean","description":"All rows matching 'filter' the caller can read (at most Keel:Bulk:MaxRows)."},"filter":{"description":"Criteria (same as /query)."},"set":{"type":"object","description":"Members to set (null clears), read like a PATCH body; key, read-only, auto-numbered, state, file and Json members are refused."},"delete":{"type":"boolean","const":true},"mode":{"type":"string","enum":["allOrNothing","validOnly"],"default":"allOrNothing"},"dryRun":{"type":"boolean","description":"Run every row and roll back (preview)."},"reason":{"type":["string","null"],"maxLength":500}}}""");
        Schema(w, "BulkResult", """{"type":"object","required":["status","mode","dryRun","total","failed","stale","forbidden","notFound","rows"],"properties":{"status":{"type":"string","enum":["committed","rolledBack","preview"]},"mode":{"type":"string","enum":["allOrNothing","validOnly"]},"dryRun":{"type":"boolean"},"total":{"type":"integer"},"updated":{"type":"integer"},"unchanged":{"type":"integer"},"deleted":{"type":"integer"},"failed":{"type":"integer"},"stale":{"type":"integer"},"forbidden":{"type":"integer"},"notFound":{"type":"integer"},"rows":{"type":"array","items":{"type":"object","required":["id","status","messages"],"properties":{"id":{"type":"string","format":"uuid"},"status":{"type":"string","enum":["failed","stale","forbidden","notFound"]},"messages":{"type":"array","items":{"type":"object","required":["text"],"properties":{"member":{"type":"string"},"text":{"type":"string"},"code":{"type":"string"}}}}}}}}}""");
    }
}
