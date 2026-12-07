using System.Net.Http.Headers;
using System.Text;
using System.Threading.Channels;

namespace Keel.TestSupport;

/// <summary>One server-sent event as a client sees it.</summary>
public sealed record SseEvent(string Event, string Data, string? Id);

/// <summary>
/// A <c>GET /api/events</c> stream read in the background (fetch-like: bearer header, <c>Accept: text/event-stream</c>). Keeps the raw text
/// so tests can assert what never crosses the wire. Dispose aborts the request.
/// </summary>
public sealed class SseStream : IAsyncDisposable
{
    private readonly Channel<SseEvent> _events = Channel.CreateUnbounded<SseEvent>();
    private readonly StringBuilder _raw = new();
    private readonly CancellationTokenSource _stop = new();
    private Task _reader = Task.CompletedTask;

    private SseStream(HttpResponseMessage response) => Response = response;

    public HttpResponseMessage Response { get; }

    /// <summary>Everything received so far.</summary>
    public string Raw { get { lock (_raw) return _raw.ToString(); } }

    public static async Task<SseStream> OpenAsync(HttpClient client, string url = "/api/events")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        var stream = new SseStream(response);
        if (response.IsSuccessStatusCode) stream._reader = stream.ReadAsync();
        return stream;
    }

    private async Task ReadAsync()
    {
        try
        {
            await using var body = await Response.Content.ReadAsStreamAsync(_stop.Token);
            using var reader = new StreamReader(body, Encoding.UTF8);
            string? type = null, id = null;
            var data = new StringBuilder();
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                lock (_raw) _raw.Append(line).Append('\n');
                if (line.Length == 0)
                {
                    if (type is not null || data.Length > 0) _events.Writer.TryWrite(new SseEvent(type ?? "message", data.ToString(), id));
                    type = null;
                    id = null;
                    data.Clear();
                    continue;
                }
                var colon = line.IndexOf(':');
                var field = colon < 0 ? line : line[..colon];
                var value = colon < 0 ? "" : line[(colon + 1)..].TrimStart(' ');
                switch (field)
                {
                    case "event": type = value; break;
                    case "id": id = value; break;
                    case "data": data.Append(data.Length > 0 ? "\n" : "").Append(value); break;
                }
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested) { }
        catch (IOException) { }
        catch (HttpRequestException) { }
        finally
        {
            _events.Writer.TryComplete();
        }
    }

    /// <summary>The next event, or null when none arrives within <paramref name="timeout"/> or the stream ended.</summary>
    public async Task<SseEvent?> NextAsync(TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        try
        {
            return await _events.Reader.WaitToReadAsync(cts.Token) && _events.Reader.TryRead(out var e) ? e : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The next event of type <paramref name="type"/> (others are skipped), or null.</summary>
    public async Task<SseEvent?> NextAsync(string type, TimeSpan? timeout = null)
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < until)
        {
            if (await NextAsync(until - DateTime.UtcNow) is not { } e) return null;
            if (e.Event == type) return e;
        }
        return null;
    }

    /// <summary>True once the server ended the stream (all queued events read).</summary>
    public async Task<bool> EndedAsync(TimeSpan timeout)
    {
        var finished = await Task.WhenAny(_reader, Task.Delay(timeout));
        return finished == _reader;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        Response.Dispose();
        try { await _reader.WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { /* aborted */ }
        _stop.Dispose();
    }
}
