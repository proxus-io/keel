using System.Text.Json;
using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>Import paths: upload and template per importable entity, and the <c>/api/imports/{importId}</c> job endpoints.</summary>
public static partial class OpenApiEmitter
{
    private static void ImportEntityPaths(Utf8JsonWriter w, EntityDescriptor e, string tag)
    {
        w.WriteStartObject($"/api/data/{e.Id}/import");
        w.WriteStartObject("post");
        Operation(w, "import" + Id(e), $"Upload a CSV or .xlsx file to import into {e.Caption} (needs the $import capability; the file is parsed and " +
            "inspected, nothing is written). Preview and commit it under /api/imports/{importId}.", tag);
        w.WriteStartArray("parameters");
        FileNameHeader(w);
        w.WriteEndArray();
        BinaryBody(w);
        Responses(w, ("201", "ImportInspection", "The inspected file: columns with suggested members, the importable members, detected formats."),
            ("413", "ProblemDetails", "The file exceeds Keel:Import:MaxBytes."), ("429", "ProblemDetails", "Too many open imports (Retry-After)."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject($"/api/data/{e.Id}/import/template");
        w.WriteStartObject("get");
        Operation(w, "importTemplate" + Id(e), $"A header-only {e.Caption} import file (the caller's importable columns, translated).", tag);
        w.WriteStartArray("parameters");
        Parameter(w, "format", "query", "string", required: false);
        Parameter(w, "delimiter", "query", "string", required: false);
        w.WriteEndArray();
        BinaryResponse(w, "The template (xlsx by default, or csv).");
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void ImportPaths(Utf8JsonWriter w)
    {
        void Path(string suffix, Action body)
        {
            w.WriteStartObject("/api/imports/{importId}" + suffix);
            w.WriteStartArray("parameters");
            Parameter(w, "importId", "path", "string", required: true, format: "uuid");
            w.WriteEndArray();
            body();
            w.WriteEndObject();
        }
        Path("", () =>
        {
            w.WriteStartObject("get");
            Operation(w, "getImport", "The caller's own import job: status, summary of the last preview or commit and the commit result.", "Import");
            Responses(w, ("200", "ImportJob", "The job."));
            w.WriteEndObject();
            w.WriteStartObject("delete");
            Operation(w, "deleteImport", "Discard an import job and its file.", "Import");
            Responses(w, ("204", null, "Deleted."), ("409", "ProblemDetails", "A commit is running."));
            w.WriteEndObject();
        });
        Path("/inspect", () =>
        {
            w.WriteStartObject("post");
            Operation(w, "inspectImport", "Parse the file again with other settings (sheet, header row, CSV delimiter and encoding).", "Import");
            Body(w, "ImportParseSettings");
            Responses(w, ("200", "ImportInspection", "The inspected file."), ("409", "ProblemDetails", "Committing or committed."));
            w.WriteEndObject();
        });
        Path("/preview", () =>
        {
            w.WriteStartObject("post");
            Operation(w, "previewImport", "Dry-run every row exactly as a POST / PATCH would (rolled back); streams start, progress, result or error events.", "Import");
            Body(w, "ImportMapping");
            EventStreamResponses(w);
            w.WriteEndObject();
        });
        Path("/commit", () =>
        {
            w.WriteStartObject("post");
            Operation(w, "commitImport", "Import the previewed file (validOnly: per batch; allOrNothing: one transaction); streams events.", "Import");
            Body(w, "ImportCommit");
            EventStreamResponses(w);
            w.WriteEndObject();
        });
        Path("/rows", () =>
        {
            w.WriteStartObject("get");
            Operation(w, "importRows", "Rows of the last preview or commit with their original cells, status and messages.", "Import");
            w.WriteStartArray("parameters");
            Parameter(w, "status", "query", "string", required: false);
            Parameter(w, "skip", "query", "integer", required: false);
            Parameter(w, "take", "query", "integer", required: false);
            w.WriteEndArray();
            Responses(w, ("200", "ImportRows", "A page of rows."));
            w.WriteEndObject();
        });
        Path("/errors", () =>
        {
            w.WriteStartObject("get");
            Operation(w, "importErrors", "The rows with errors as a file (original cells plus a translated Errors column).", "Import");
            w.WriteStartArray("parameters");
            Parameter(w, "format", "query", "string", required: false);
            w.WriteEndArray();
            BinaryResponse(w, "The errors file (xlsx by default, or csv).");
            w.WriteEndObject();
        });
    }

    private static void FileNameHeader(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("name", "X-File-Name");
        w.WriteString("in", "header");
        w.WriteBoolean("required", false);
        w.WriteString("description", "The original file name, percent-encoded UTF-8 (display only; sanitized).");
        w.WriteStartObject("schema");
        w.WriteString("type", "string");
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void BinaryBody(Utf8JsonWriter w)
    {
        w.WriteStartObject("requestBody");
        w.WriteBoolean("required", true);
        w.WriteStartObject("content");
        w.WriteStartObject("application/octet-stream");
        w.WriteStartObject("schema");
        w.WriteString("type", "string");
        w.WriteString("format", "binary");
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void EventStreamResponses(Utf8JsonWriter w)
    {
        w.WriteStartObject("responses");
        w.WriteStartObject("200");
        w.WriteString("description", "text/event-stream: start {total,batchSize,mode}, progress {done,new,update,unchanged,error,committed?}, " +
            "then result {status,hash?,summary,warnings,...} or error {status,code,detail,traceId}.");
        w.WriteStartObject("content");
        w.WriteStartObject("text/event-stream");
        w.WriteStartObject("schema");
        w.WriteString("type", "string");
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
        foreach (var (status, text) in new[] { ("409", "Job state, stale preview or already committed."), ("429", "Rate or concurrency limit (Retry-After).") })
        {
            w.WriteStartObject(status);
            w.WriteString("description", text);
            w.WriteStartObject("content");
            w.WriteStartObject("application/problem+json");
            w.WritePropertyName("schema");
            Ref(w, "ProblemDetails");
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
        }
        Problems(w);
        w.WriteEndObject();
    }

    internal static void ImportSchemas(Utf8JsonWriter w)
    {
        Schema(w, "ImportInspection", """{"type":"object","required":["importId","entity","fileName","format","sheet","headerRow","rowCount","columns","members","matchMember","detected","limits","expiresAt"],"properties":{"importId":{"type":"string","format":"uuid"},"entity":{"type":"string"},"fileName":{"type":"string"},"format":{"type":"string","enum":["csv","xlsx"]},"encoding":{"type":"string"},"delimiter":{"type":"string","enum":["comma","semicolon","tab","pipe"]},"sheets":{"type":["array","null"],"items":{"type":"string"}},"sheet":{"type":"integer"},"headerRow":{"type":"integer"},"rowCount":{"type":"integer"},"columns":{"type":"array","items":{"type":"object","properties":{"index":{"type":"integer"},"header":{"type":"string"},"samples":{"type":"array","items":{"type":"string"}},"suggested":{"type":"string"},"suggestedMatch":{"type":"string","enum":["display","key","id"]},"errorsColumn":{"type":"boolean"},"duplicate":{"type":"boolean"}}}},"members":{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"caption":{"type":"string"},"dataType":{"type":"string"},"required":{"type":"boolean"},"create":{"type":"boolean"},"write":{"type":"boolean"},"match":{"type":"boolean"},"isKey":{"type":"boolean"},"reference":{"type":"string"},"matchModes":{"type":"array","items":{"type":"string","enum":["display","key","id"]}},"matchCaptions":{"type":"object","properties":{"display":{"type":"string"},"key":{"type":"string"}}},"enumValues":{"type":"array","items":{"type":"object","properties":{"value":{"type":"string"},"caption":{"type":"string"}}}}}}},"matchMember":{"type":["string","null"]},"detected":{"type":"object","properties":{"numberFormat":{"type":"string","enum":["comma","dot"]},"dateFormat":{"type":"string","enum":["dmy","mdy","ymd"]},"ambiguousNumbers":{"type":"boolean"}}},"limits":{"type":"object","properties":{"maxRows":{"type":"integer"},"maxColumns":{"type":"integer"},"maxBytes":{"type":"integer","format":"int64"},"maxAtomicRows":{"type":"integer"}}},"expiresAt":{"type":"string","format":"date-time"}}}""");
        Schema(w, "ImportParseSettings", """{"type":"object","additionalProperties":false,"properties":{"sheet":{"type":"integer","minimum":0,"maximum":49},"headerRow":{"type":"integer","minimum":1,"maximum":1000},"delimiter":{"type":["string","null"],"enum":["comma","semicolon","tab","pipe",null]},"encoding":{"type":["string","null"],"enum":["utf-8","utf-16le","utf-16be","windows-1254","windows-1252","iso-8859-9",null]}}}""");
        Schema(w, "ImportMapping", """{"type":"object","additionalProperties":false,"required":["columns"],"properties":{"columns":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["index"],"properties":{"index":{"type":"integer","minimum":0},"member":{"type":["string","null"]},"match":{"type":["string","null"],"enum":["display","key","id",null]}}}},"options":{"type":"object","additionalProperties":false,"properties":{"numberFormat":{"type":"string","enum":["comma","dot"]},"dateFormat":{"type":"string","enum":["dmy","mdy","ymd"]},"timeZone":{"type":"string"},"emptyCells":{"type":"string","enum":["keep","clear"]},"trim":{"type":"boolean"}}}}}""");
        Schema(w, "ImportCommit", """{"type":"object","additionalProperties":false,"required":["mode","hash"],"properties":{"mode":{"type":"string","enum":["validOnly","allOrNothing"]},"hash":{"type":"string","description":"The hash of the preview's result event."},"reason":{"type":["string","null"],"maxLength":500}}}""");
        Schema(w, "ImportSummary", """{"type":"object","properties":{"total":{"type":"integer"},"new":{"type":"integer"},"update":{"type":"integer"},"unchanged":{"type":"integer"},"error":{"type":"integer"},"skipped":{"type":"integer"},"failed":{"type":"integer"}}}""");
        Schema(w, "ImportJob", """{"type":"object","required":["id","entity","fileName","format","status","previews","createdAt","expiresAt"],"properties":{"id":{"type":"string","format":"uuid"},"entity":{"type":"string"},"fileName":{"type":"string"},"format":{"type":"string","enum":["csv","xlsx"]},"status":{"type":"string","enum":["uploaded","previewed","committing","committed","interrupted"]},"previews":{"type":"integer"},"createdAt":{"type":"string","format":"date-time"},"expiresAt":{"type":"string","format":"date-time"},"hash":{"type":"string"},"summary":{"$ref":"#/components/schemas/ImportSummary"},"warnings":{"type":"array","items":{"type":"object","properties":{"code":{"type":"string"},"column":{"type":"integer"},"rows":{"type":"integer"},"message":{"type":"string"}}}},"result":{"type":"object","properties":{"status":{"type":"string"},"mode":{"type":"string"},"created":{"type":"integer"},"updated":{"type":"integer"},"unchanged":{"type":"integer"},"failed":{"type":"integer"},"skipped":{"type":"integer"},"committed":{"type":"integer"}}}}}""");
        Schema(w, "ImportRows", """{"type":"object","required":["total","columns","rows"],"properties":{"total":{"type":"integer"},"columns":{"type":"array","items":{"type":"object","properties":{"index":{"type":"integer"},"header":{"type":"string"},"member":{"type":"string"}}}},"rows":{"type":"array","items":{"type":"object","properties":{"row":{"type":"integer"},"status":{"type":"string","enum":["new","update","unchanged","error","skipped","failed"]},"cells":{"type":"array","items":{"type":"string"}},"errors":{"type":"object","additionalProperties":{"type":"array","items":{"type":"string"}}}}}}}}""");
    }
}
