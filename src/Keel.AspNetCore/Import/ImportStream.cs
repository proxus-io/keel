using System.Buffers;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Keel.AspNetCore.Import;

/// <summary>
/// The <c>text/event-stream</c> of a preview or commit: <c>start</c>, <c>progress</c> × n, then <c>result</c> or <c>error</c>. Each event
/// is one JSON object on one <c>data:</c> line, flushed at once (response buffering disabled, <c>X-Accel-Buffering: no</c>).
/// </summary>
internal sealed class ImportStream(HttpContext http)
{
    public bool Started { get; private set; }

    public async Task StartAsync(CancellationToken ct)
    {
        var response = http.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "text/event-stream; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Started = true;
        await response.StartAsync(ct);
    }

    public async Task SendAsync(string name, Action<Utf8JsonWriter> write, CancellationToken ct)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        buffer.Write("event: "u8);
        buffer.Write(System.Text.Encoding.UTF8.GetBytes(name));
        buffer.Write("\ndata: "u8);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            write(w);
            w.WriteEndObject();
        }
        buffer.Write("\n\n"u8);
        await http.Response.Body.WriteAsync(buffer.WrittenMemory, ct);
        await http.Response.Body.FlushAsync(ct);
    }
}
