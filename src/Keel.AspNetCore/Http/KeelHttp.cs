using System.IO.Pipelines;
using System.Text.Json;
using Keel.Runtime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Keel.AspNetCore.Http;

/// <summary>Transport-level client errors (401, 413, 415) raised by the HTTP layer itself.</summary>
public sealed class KeelHttpException(int statusCode, string message) : KeelException(statusCode, message);

/// <summary>RFC 9457 problem details written with <see cref="Utf8JsonWriter"/> (no serializer, no reflection).</summary>
public static class KeelProblem
{
    public const string ContentType = "application/problem+json";

    /// <summary>Writes the problem; <paramref name="error"/> adds its <see cref="KeelException.Errors"/> (<c>errors</c>: member →
    /// messages, <c>""</c> = object-level, the ASP.NET ValidationProblemDetails shape) and extension members.</summary>
    public static async Task WriteAsync(HttpContext http, int status, string detail, KeelException? error = null)
    {
        if (http.Response.HasStarted)
        {
            http.Abort();
            return;
        }
        using var buffer = new PooledBufferWriter(512);
        await using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("type", TypeUri(status));
            w.WriteString("title", ReasonPhrases.GetReasonPhrase(status));
            w.WriteNumber("status", status);
            w.WriteString("detail", detail);
            w.WriteString("traceId", TraceId(http));
            if (error?.Code is { } code) w.WriteString("code", code);
            // A single-field error (body reader) carries the (localized) detail; validation problems carry their own map.
            var errors = error is KeelQueryException { Field: { } field } and not KeelValidationException
                ? new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [detail] }
                : error?.Errors;
            WriteMap(w, "errors", errors);
            WriteMap(w, "errorCodes", error switch
            {
                KeelValidationException v => v.ErrorCodes,
                KeelQueryException { Field: { } f, Code: { } c } => new Dictionary<string, string[]>(StringComparer.Ordinal) { [f] = [c] },
                _ => null,
            });
            error?.WriteExtensions(w);
            w.WriteEndObject();
        }
        http.Response.StatusCode = status;
        http.Response.ContentType = ContentType;
        http.Response.ContentLength = buffer.WrittenCount;
        http.Response.Headers.CacheControl = "no-store";
        await http.Response.Body.WriteAsync(buffer.WrittenMemory, http.RequestAborted);
    }

    private static void WriteMap(Utf8JsonWriter w, string name, IReadOnlyDictionary<string, string[]>? map)
    {
        if (map is not { Count: > 0 }) return;
        w.WriteStartObject(name);
        foreach (var (member, messages) in map.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            w.WriteStartArray(member);
            foreach (var message in messages) w.WriteStringValue(message);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    /// <summary>
    /// The detail of <paramref name="error"/> in the caller's locale: <c>msg:{Code}</c> formatted with its arguments (captions resolved
    /// through <paramref name="text"/>), else the exception's English message.
    /// </summary>
    public static string Localize(KeelException error, Keel.Runtime.I18n.TextSource? text, Keel.Metadata.ModelRegistry? registry)
    {
        if (text is null || error.Code is not { } code || text.Find(Keel.Runtime.I18n.TextSource.Keys.Message(code)) is not { } template)
            return error.Message;
        var args = new (string Name, string Value)[error.Args.Count];
        for (var i = 0; i < args.Length; i++)
        {
            var a = error.Args[i];
            args[i] = (a.Name, a.Kind switch
            {
                MessageArgKind.Entity when registry?.Find(a.Value) is { } e => text.Entity(e),
                MessageArgKind.Action when registry?.FindAction(a.Value) is { } act => text.Action(act),
                MessageArgKind.Member when FindMember(registry, a.Value) is { } m => text.MemberInMessage(m),
                MessageArgKind.Member => a.Value[(a.Value.LastIndexOf('.') + 1)..],
                _ => a.Value,
            });
        }
        return Keel.Runtime.I18n.TextSource.Format(template, args);
    }

    private static Keel.Metadata.MemberDescriptor? FindMember(Keel.Metadata.ModelRegistry? registry, string memberId)
    {
        var dot = memberId.LastIndexOf('.');
        if (registry is null || dot <= 0) return null;
        var entity = registry.Find(memberId[..dot]) ?? registry.ParametersObjects.FirstOrDefault(p => p.Id == memberId[..dot]);
        return entity?.FindMember(memberId[(dot + 1)..]);
    }

    /// <summary>
    /// The id that correlates this response with logs and traces: the W3C trace id of the current activity (what OpenTelemetry
    /// exporters and the log scope record), else ASP.NET Core's <see cref="HttpContext.TraceIdentifier"/>.
    /// </summary>
    public static string TraceId(HttpContext http) =>
        System.Diagnostics.Activity.Current is { IdFormat: System.Diagnostics.ActivityIdFormat.W3C } activity
            ? activity.TraceId.ToHexString()
            : http.TraceIdentifier;

    private static string TypeUri(int status) => status switch
    {
        400 => "https://tools.ietf.org/html/rfc9110#section-15.5.1",
        401 => "https://tools.ietf.org/html/rfc9110#section-15.5.2",
        403 => "https://tools.ietf.org/html/rfc9110#section-15.5.4",
        404 => "https://tools.ietf.org/html/rfc9110#section-15.5.5",
        405 => "https://tools.ietf.org/html/rfc9110#section-15.5.6",
        406 => "https://tools.ietf.org/html/rfc9110#section-15.5.7",
        409 => "https://tools.ietf.org/html/rfc9110#section-15.5.10",
        413 => "https://tools.ietf.org/html/rfc9110#section-15.5.14",
        415 => "https://tools.ietf.org/html/rfc9110#section-15.5.16",
        429 => "https://tools.ietf.org/html/rfc6585#section-4",
        503 => "https://tools.ietf.org/html/rfc9110#section-15.6.4",
        _ => "https://tools.ietf.org/html/rfc9110#section-15.6.1",
    };
}

/// <summary>
/// A JSON response built in a pooled buffer and sent in one piece once the handler succeeded, so an error raised half-way
/// (e.g. while streaming rows from the database) still becomes a clean problem response instead of a truncated body.
/// </summary>
internal sealed class JsonResponse : IAsyncDisposable
{
    private readonly PooledBufferWriter _buffer = new(16 * 1024);

    public JsonResponse() => Writer = new Utf8JsonWriter(_buffer);

    public Utf8JsonWriter Writer { get; }

    /// <summary>The bytes written so far (flush <see cref="Writer"/> first).</summary>
    public ReadOnlyMemory<byte> Written => _buffer.WrittenMemory;

    public async Task SendAsync(HttpContext http, int status = StatusCodes.Status200OK)
    {
        await Writer.FlushAsync(http.RequestAborted);
        await SendBytesAsync(http, _buffer.WrittenMemory, status);
    }

    public static async Task SendBytesAsync(HttpContext http, ReadOnlyMemory<byte> body, int status = StatusCodes.Status200OK)
    {
        http.Response.StatusCode = status;
        http.Response.ContentType = "application/json; charset=utf-8";
        http.Response.ContentLength = body.Length;
        await http.Response.Body.WriteAsync(body, http.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        await Writer.DisposeAsync();
        _buffer.Dispose();
    }
}

/// <summary>Reads a JSON request body through the request <see cref="System.IO.Pipelines.PipeReader"/> with a hard size cap.</summary>
internal static class RequestBody
{
    /// <summary>Returns the whole body in a pooled buffer (dispose it). 415 for non-JSON content types, 413 above <paramref name="maxBytes"/>.</summary>
    public static async Task<PooledBufferWriter> ReadJsonAsync(HttpContext http, long maxBytes)
    {
        var request = http.Request;
        if (!IsJson(request.ContentType))
            throw new KeelHttpException(StatusCodes.Status415UnsupportedMediaType, "The request body must be application/json.");
        if (request.ContentLength > maxBytes) throw TooLarge(maxBytes);
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = maxBytes;

        var reader = request.BodyReader;
        var output = new PooledBufferWriter((int)Math.Min(maxBytes, Math.Max(request.ContentLength ?? 4096, 256)));
        try
        {
            while (true)
            {
                ReadResult result;
                try
                {
                    result = await reader.ReadAsync(http.RequestAborted);
                }
                catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
                {
                    throw TooLarge(maxBytes);
                }
                var buffer = result.Buffer;
                if (output.WrittenCount + buffer.Length > maxBytes)
                {
                    reader.AdvanceTo(buffer.End);
                    throw TooLarge(maxBytes);
                }
                foreach (var segment in buffer)
                {
                    segment.Span.CopyTo(output.GetSpan(segment.Length));
                    output.Advance(segment.Length);
                }
                reader.AdvanceTo(buffer.End);
                if (result.IsCompleted || result.IsCanceled) break;
            }
            if (output.WrittenCount == 0) throw new KeelQueryException("Empty body.");
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }

    private static KeelHttpException TooLarge(long maxBytes) =>
        new(StatusCodes.Status413PayloadTooLarge, $"The request body exceeds {maxBytes} bytes.");

    private static bool IsJson(string? contentType)
    {
        if (contentType is null || !MediaTypeHeaderValue.TryParse(contentType, out var media) || media.MediaType.Value is not { } type)
            return false;
        if (media.Charset.HasValue && !media.Charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase)) return false;
        return type.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || (type.StartsWith("application/", StringComparison.OrdinalIgnoreCase) && type.EndsWith("+json", StringComparison.OrdinalIgnoreCase));
    }
}
