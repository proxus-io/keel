using System.Text.Json;
using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>File attachment paths: upload, pending preview and the per-member download.</summary>
public static partial class OpenApiEmitter
{
    private static void FileDownloadPath(Utf8JsonWriter w, EntityDescriptor e, MemberDescriptor m, string tag)
    {
        w.WriteStartObject($"/api/data/{e.Id}/{{id}}/files/{m.Name}");
        w.WriteStartArray("parameters");
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        w.WriteStartObject("get");
        Operation(w, "download" + Id(e) + m.Name, $"Download the {m.Caption} file of a {e.Caption} (read permission on the object and the member).", tag);
        w.WriteStartArray("parameters");
        Parameter(w, "inline", "query", "integer", required: false);
        w.WriteEndArray();
        BinaryResponse(w, "The file: attachment and application/octet-stream unless inline=1 and the stored type is a raster image.");
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void FilePaths(Utf8JsonWriter w)
    {
        w.WriteStartObject("/api/files");
        w.WriteStartObject("post");
        Operation(w, "uploadFile", "Upload a file for a [File] member (raw body; needs write or create permission on the member). The file stays pending, " +
            "visible to its uploader only, until it is saved in the member; unsaved uploads are removed after Keel:Files:PendingTtlHours.", "Files");
        w.WriteStartArray("parameters");
        Parameter(w, "entity", "query", "string", required: true);
        Parameter(w, "member", "query", "string", required: true);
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
        Responses(w, ("201", "UploadedFile", "The pending file."), ("413", "ProblemDetails", "The file exceeds the member's size limit."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/files/{fileId}");
        w.WriteStartArray("parameters");
        Parameter(w, "fileId", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        w.WriteStartObject("get");
        Operation(w, "getPendingFile", "Download the caller's own pending upload (preview before save); any other file is 404.", "Files");
        w.WriteStartArray("parameters");
        Parameter(w, "inline", "query", "integer", required: false);
        w.WriteEndArray();
        BinaryResponse(w, "The file (same headers as the member download).");
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void BinaryResponse(Utf8JsonWriter w, string description)
    {
        w.WriteStartObject("responses");
        w.WriteStartObject("200");
        w.WriteString("description", description);
        w.WriteStartObject("content");
        w.WriteStartObject("application/octet-stream");
        w.WriteStartObject("schema");
        w.WriteString("type", "string");
        w.WriteString("format", "binary");
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
        Problems(w);
        w.WriteEndObject();
    }
}
