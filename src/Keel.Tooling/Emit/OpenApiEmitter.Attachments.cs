using System.Text.Json;
using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>Attachment paths of <c>[Attachments]</c> entities: list, upload, download and remove.</summary>
public static partial class OpenApiEmitter
{
    private static void AttachmentPaths(Utf8JsonWriter w, EntityDescriptor e, string tag)
    {
        w.WriteStartObject($"/api/data/{e.Id}/{{id}}/attachments");
        w.WriteStartArray("parameters");
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        w.WriteStartObject("get");
        Operation(w, "attachments" + Id(e), $"The attachments of a {e.Caption}, oldest first (read permission on the object; 404 when hidden or denied).", tag);
        Responses(w, ("200", "AttachmentList", "The attachments, the limits and whether the caller may add / remove them."));
        w.WriteEndObject();
        w.WriteStartObject("post");
        Operation(w, "attach" + Id(e), $"Attach a file to a {e.Caption} (raw body; write permission on the object). The type is sniffed from the bytes " +
            "and must be accepted; size and count limits apply. Audited on the owner.", tag);
        w.WriteStartArray("parameters");
        w.WriteStartObject();
        w.WriteString("name", "X-File-Name");
        w.WriteString("in", "header");
        w.WriteBoolean("required", false);
        w.WriteString("description", "The original file name, percent-encoded UTF-8 (display only; sanitized).");
        w.WriteStartObject("schema");
        w.WriteString("type", "string");
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndArray();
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
        Responses(w, ("201", "AttachmentItem", "The new attachment."), ("413", "ProblemDetails", "The file exceeds the size limit."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject($"/api/data/{e.Id}/{{id}}/attachments/{{attachmentId}}");
        w.WriteStartArray("parameters");
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        Parameter(w, "attachmentId", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        w.WriteStartObject("get");
        Operation(w, "downloadAttachment" + Id(e), $"Download an attachment of a {e.Caption} (always attachment / application/octet-stream).", tag);
        BinaryResponse(w, "The file.");
        w.WriteEndObject();
        w.WriteStartObject("delete");
        Operation(w, "removeAttachment" + Id(e), $"Remove an attachment of a {e.Caption} (write permission on the object; audited).", tag);
        Responses(w, ("204", null, "Removed."));
        w.WriteEndObject();
        w.WriteEndObject();
    }
}
