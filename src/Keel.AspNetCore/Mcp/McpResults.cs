using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Mcp;

namespace Keel.AspNetCore.Mcp;

/// <summary>
/// Shapes REST outcomes as MCP tool results: success ⇒ <c>{"untrusted":true,"data":&lt;REST body&gt;}</c>; failure ⇒ <c>isError</c> with
/// <c>{"untrusted":true,"error":&lt;problem details without type/title&gt;}</c> (status, Keel <c>code</c>, localized <c>detail</c>, per-member
/// <c>errors</c> / <c>errorCodes</c>, traceId — never stack traces). A result above <see cref="KeelMcpOptions.MaxResponseBytes"/> keeps as
/// many <c>rows</c> / <c>groups</c> as fit (its <c>next</c> cursor is dropped) and says so in <c>truncated</c>; other bodies are cut.
/// </summary>
internal static class McpResults
{
    public const string UntrustedMeta = "keel/untrusted";
    private static readonly IReadOnlyDictionary<string, bool> Meta = new Dictionary<string, bool>(StringComparer.Ordinal) { [UntrustedMeta] = true };
    private const int Envelope = 1024;

    public static McpToolResult From(RestResult result, int maxBytes) => result.IsSuccess
        ? new McpToolResult(Success(result.Body.Length == 0 ? "{}"u8.ToArray() : result.Body, maxBytes)) { Meta = Meta }
        : new McpToolResult(Error(result)) { IsError = true, Meta = Meta };

    private static string Success(byte[] body, int maxBytes)
    {
        if (body.Length + Envelope <= maxBytes)
            return Write(w =>
            {
                w.WriteBoolean("untrusted", true);
                w.WritePropertyName("data");
                w.WriteRawValue(body, skipInputValidation: true);
            });
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var listName = root.ValueKind != JsonValueKind.Object ? null
            : root.TryGetProperty("rows", out var r) && r.ValueKind == JsonValueKind.Array ? "rows"
            : root.TryGetProperty("groups", out var g) && g.ValueKind == JsonValueKind.Array ? "groups" : null;
        if (listName is null)
        {
            var budget = Math.Max(0, maxBytes - Envelope);
            var text = Encoding.UTF8.GetString(body);
            var cut = text.Length > budget / 2 ? text[..(budget / 2)] : text; // JSON escaping may double the size
            return Write(w =>
            {
                w.WriteBoolean("untrusted", true);
                w.WriteString("partial", cut);
                WriteTruncated(w, null, null, maxBytes);
            });
        }
        var items = root.GetProperty(listName);
        var kept = new List<JsonElement>();
        long size = 0;
        foreach (var p in root.EnumerateObject())
            if (p.Name != listName) size += p.Value.GetRawText().Length + p.Name.Length + 4;
        foreach (var item in items.EnumerateArray())
        {
            var length = Encoding.UTF8.GetByteCount(item.GetRawText()) + 1;
            if (size + length + Envelope > maxBytes) break;
            size += length;
            kept.Add(item);
        }
        return Write(w =>
        {
            w.WriteBoolean("untrusted", true);
            w.WriteStartObject("data");
            foreach (var p in root.EnumerateObject())
            {
                if (p.Name == listName)
                {
                    w.WriteStartArray(listName);
                    foreach (var item in kept) item.WriteTo(w);
                    w.WriteEndArray();
                }
                else if (p.Name == "next")
                {
                    w.WriteNull("next");
                }
                else
                {
                    p.WriteTo(w);
                }
            }
            w.WriteEndObject();
            WriteTruncated(w, kept.Count, items.GetArrayLength(), maxBytes);
        });
    }

    private static void WriteTruncated(Utf8JsonWriter w, int? kept, int? total, int maxBytes)
    {
        w.WriteStartObject("truncated");
        if (kept is { } k) w.WriteNumber("returned", k);
        if (total is { } t) w.WriteNumber("of", t);
        w.WriteString("note", $"The result exceeded {maxBytes} bytes and was truncated. Ask for fewer rows ('take') or fewer members ('select'), " +
            "or narrow the filter.");
        w.WriteEndObject();
    }

    private static string Error(RestResult result)
    {
        JsonDocument? doc = null;
        try
        {
            doc = result.Body.Length > 0 ? JsonDocument.Parse(result.Body) : null;
        }
        catch (JsonException)
        {
            doc = null;
        }
        using (doc)
            return Write(w =>
            {
                w.WriteBoolean("untrusted", true);
                w.WriteStartObject("error");
                if (doc?.RootElement is { ValueKind: JsonValueKind.Object } problem)
                {
                    foreach (var p in problem.EnumerateObject())
                        if (p.Name is not ("type" or "title")) p.WriteTo(w);
                }
                else
                {
                    w.WriteNumber("status", result.Status);
                }
                w.WriteEndObject();
            });
    }

    private static string Write(Action<Utf8JsonWriter> writeMembers)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            writeMembers(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
