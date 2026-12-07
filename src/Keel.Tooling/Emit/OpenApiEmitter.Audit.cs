using System.Text.Json;
using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>Export and history paths.</summary>
public static partial class OpenApiEmitter
{
    private static void ExportPath(Utf8JsonWriter w, EntityDescriptor e, string tag)
    {
        w.WriteStartObject($"/api/data/{e.Id}/export");
        w.WriteStartObject("post");
        Operation(w, "export" + Id(e), $"Export {e.Caption} rows (filter, sort and select of the list; streaming CSV or XLSX, row-limited).", tag);
        w.WriteStartArray("parameters");
        EnumParameter(w, "format", "csv", "xlsx");
        Parameter(w, "tz", "query", "string", required: false);
        EnumParameter(w, "delimiter", "comma", "semicolon");
        EnumParameter(w, "decimal", "point", "comma");
        w.WriteEndArray();
        Body(w, "QueryRequest");
        w.WriteStartObject("responses");
        w.WriteStartObject("200");
        w.WriteString("description", "The file (Content-Disposition: attachment).");
        w.WriteStartObject("content");
        foreach (var type in new[] { "text/csv", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" })
        {
            w.WriteStartObject(type);
            w.WriteStartObject("schema");
            w.WriteString("type", "string");
            w.WriteString("format", "binary");
            w.WriteEndObject();
            w.WriteEndObject();
        }
        w.WriteEndObject();
        w.WriteEndObject();
        Problems(w);
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void HistoryPath(Utf8JsonWriter w, EntityDescriptor e, string tag)
    {
        w.WriteStartObject($"/api/data/{e.Id}/{{id}}/history");
        w.WriteStartArray("parameters");
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
        w.WriteStartObject("get");
        Operation(w, "history" + Id(e), $"Change history of a {e.Caption} and its parts, newest first (members the caller cannot read are removed).", tag);
        w.WriteStartArray("parameters");
        Parameter(w, "take", "query", "integer", required: false);
        Parameter(w, "before", "query", "string", required: false);
        w.WriteEndArray();
        Responses(w, ("200", "HistoryResult", "One page of history entries."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void EnumParameter(Utf8JsonWriter w, string name, params string[] values)
    {
        w.WriteStartObject();
        w.WriteString("name", name);
        w.WriteString("in", "query");
        w.WriteBoolean("required", false);
        w.WriteStartObject("schema");
        w.WriteString("type", "string");
        w.WriteStartArray("enum");
        foreach (var v in values) w.WriteStringValue(v);
        w.WriteEndArray();
        w.WriteString("default", values[0]);
        w.WriteEndObject();
        w.WriteEndObject();
    }
}
