using Keel.AspNetCore.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Schedules;

/// <summary>The outcome of one in-process call: status, body and the <c>Content-Disposition</c> file name when one was sent.</summary>
internal sealed record InvokeResult(int Status, byte[] Body, string? FileName, string? ContentType)
{
    public bool IsSuccess => Status is >= 200 and < 300;
}

/// <summary>
/// Runs a Keel REST handler in process as a user resolved by framework code (<see cref="RunAsIdentity"/>), like the MCP bridge does for
/// a caller: the same handler, permissions, criteria, object sets, export pipeline, problem codes and limits as the REST API, so schedules
/// cannot drift from what the user sees. The response body is capped (<paramref name="maxBytes"/>: a larger body fails the call).
/// </summary>
internal static class ScheduleInvoker
{
    public static readonly RequestDelegate Export = KeelHandler.Wrap("schedule.export", ExportEndpoints.ExportAsync);
    public static readonly RequestDelegate Query = KeelHandler.Wrap("schedule.query", DataEndpoints.QueryAsync);
    public static readonly RequestDelegate SetGet = KeelHandler.Wrap("schedule.objectSet.get", ObjectSetEndpoints.GetAsync);
    public static readonly RequestDelegate SetRows = KeelHandler.Wrap("schedule.objectSet", ObjectSetEndpoints.RowsAsync);
    public static readonly RequestDelegate Alarms = KeelHandler.Wrap("schedule.alarms", Keel.AspNetCore.Alarms.AlarmEndpoints.ListAsync);

    public static async Task<InvokeResult> InvokeAsync(IServiceProvider services, RunAsIdentity identity, string? locale, RequestDelegate handler,
        string method, string path, RouteValueDictionary routes, string? queryString, byte[]? body, long maxBytes, TimeSpan timeout,
        CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Items[KeelCall.RunAsItem] = identity;
        http.Items[KeelCall.ChannelItem] = identity.Channel;
        var request = http.Request;
        request.Method = method;
        request.Scheme = "https";
        request.Host = new HostString("keel.schedule");
        request.Path = path;
        request.RouteValues = routes;
        if (queryString is not null) request.QueryString = new QueryString(queryString);
        if (locale is not null) request.Headers[I18n.LocaleResolver.Header] = locale;
        if (body is not null)
        {
            request.ContentType = "application/json";
            request.ContentLength = body.Length;
            request.Body = new MemoryStream(body, writable: false);
        }
        using var output = new CappedStream(maxBytes);
        http.Response.Body = output;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        http.RequestAborted = deadline.Token;
        try
        {
            await handler(http);
        }
        catch (InvalidOperationException) when (output.Exceeded)
        {
            return new InvokeResult(StatusCodes.Status413PayloadTooLarge, [], null, null);
        }
        ct.ThrowIfCancellationRequested();
        if (output.Exceeded) return new InvokeResult(StatusCodes.Status413PayloadTooLarge, [], null, null);
        if (deadline.IsCancellationRequested && output.Length == 0) return new InvokeResult(StatusCodes.Status504GatewayTimeout, [], null, null);
        var disposition = http.Response.Headers.ContentDisposition.ToString();
        string? fileName = null;
        if (disposition.Length > 0 && System.Net.Http.Headers.ContentDispositionHeaderValue.TryParse(disposition, out var parsed))
            fileName = (parsed.FileNameStar ?? parsed.FileName)?.Trim('"');
        return new InvokeResult(http.Response.StatusCode, output.ToArray(), fileName, http.Response.ContentType);
    }

    /// <summary>A memory stream that refuses to grow beyond its cap (the write throws and <see cref="Exceeded"/> is set).</summary>
    private sealed class CappedStream(long max) : MemoryStream
    {
        public bool Exceeded { get; private set; }

        public override void Write(byte[] buffer, int offset, int count) { Check(count); base.Write(buffer, offset, count); }

        public override void Write(ReadOnlySpan<byte> buffer) { Check(buffer.Length); base.Write(buffer); }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Check(count);
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Check(buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
        }

        public override void WriteByte(byte value) { Check(1); base.WriteByte(value); }

        private void Check(int count)
        {
            if (Length + count <= max) return;
            Exceeded = true;
            throw new InvalidOperationException("The report exceeds Keel:Schedules:MaxFileBytes.");
        }
    }
}
