using System.Net.Http.Headers;
using System.Text;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Sql;

namespace Keel.Data.ClickHouse;

public sealed class ClickHouseOptions
{
    /// <summary>HTTP interface, e.g. <c>http://localhost:8123/</c>.</summary>
    public required Uri Endpoint { get; init; }
    public string User { get; init; } = "default";
    public string? Password { get; init; }
    /// <summary>Default database for unqualified names (Keel statements are always qualified).</summary>
    public string Database { get; init; } = "default";
}

/// <summary>A ClickHouse server error (HTTP status and <c>Code: N</c> from the response).</summary>
public sealed class ClickHouseException(string message, int code = 0, Exception? inner = null) : Exception(message, inner)
{
    public int Code { get; } = code;
}

/// <summary>
/// Minimal ClickHouse HTTP client (no driver): statements in the POST body, typed query parameters as <c>param_pN</c>
/// URL arguments, settings as URL arguments, credentials in <c>X-ClickHouse-User</c>/<c>X-ClickHouse-Key</c> headers.
/// </summary>
public sealed class ClickHouseClient(HttpClient http, ClickHouseOptions options)
{
    public ClickHouseOptions Options { get; } = options;

    /// <summary>Runs a statement without a result (DDL, INSERT .. SELECT, ...).</summary>
    public async Task ExecuteAsync(string sql, IReadOnlyDictionary<string, string>? settings = null, CancellationToken cancellationToken = default)
    {
        using var request = Request(Url(settings, null), new StringContent(sql, Encoding.UTF8, "text/plain"));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureSuccess(response, cancellationToken);
    }

    /// <summary>
    /// Runs a compiled SELECT with its parameters; the caller owns (and must dispose) the streamed response.
    /// <paramref name="settings"/> typically selects the output format.
    /// </summary>
    public async Task<HttpResponseMessage> QueryAsync(SqlCommandSpec spec, IReadOnlyDictionary<string, string> settings,
        CancellationToken cancellationToken = default)
    {
        var request = Request(Url(settings, spec.Parameters), new StringContent(spec.Sql, Encoding.UTF8, "text/plain"));
        HttpResponseMessage? response = null;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await EnsureSuccess(response, cancellationToken);
            return response;
        }
        catch
        {
            response?.Dispose();
            throw;
        }
        finally
        {
            request.Dispose();
        }
    }

    /// <summary>Runs a SELECT whose single scalar result is returned as text (tests, diagnostics, tooling).
    /// <paramref name="settings"/> are added as URL arguments (e.g. <see cref="ClickHouseTenantPolicy.Setting"/>).</summary>
    public async Task<string> QueryScalarAsync(string sql, CancellationToken cancellationToken = default,
        params IEnumerable<KeyValuePair<string, string>> settings)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal) { ["default_format"] = "TabSeparatedRaw" };
        foreach (var (k, v) in settings) all[k] = v;
        using var request = Request(Url(all, null), new StringContent(sql, Encoding.UTF8, "text/plain"));
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccess(response, cancellationToken);
        return (await response.Content.ReadAsStringAsync(cancellationToken)).TrimEnd('\n');
    }

    /// <summary>
    /// <c>INSERT INTO table (columns) FORMAT RowBinary</c> with <paramref name="rowBinary"/> as the body. The
    /// <paramref name="deduplicationToken"/> makes retries of the same block idempotent (MergeTree with
    /// <c>non_replicated_deduplication_window</c> &gt; 0, see <see cref="ClickHouseDdl"/>).
    /// </summary>
    public async Task InsertRowBinaryAsync(string table, IEnumerable<string> columns, ReadOnlyMemory<byte> rowBinary,
        string? deduplicationToken, CancellationToken cancellationToken = default)
    {
        var settings = new Dictionary<string, string>
        {
            ["query"] = $"INSERT INTO {table} ({string.Join(", ", columns)}) FORMAT RowBinary",
        };
        if (deduplicationToken is not null) settings["insert_deduplication_token"] = deduplicationToken;
        var content = new ReadOnlyMemoryContent(rowBinary);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var request = Request(Url(settings, null), content);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var activity = KeelInstrumentation.StartStatement(ClickHouseExecutor.Db, "INSERT");
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await EnsureSuccess(response, cancellationToken);
        }
        catch (Exception ex)
        {
            KeelInstrumentation.EndStatement(activity, ClickHouseExecutor.Db, "INSERT", started, error: ex);
            throw;
        }
        KeelInstrumentation.EndStatement(activity, ClickHouseExecutor.Db, "INSERT", started);
    }

    private HttpRequestMessage Request(Uri url, HttpContent content)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Add("X-ClickHouse-User", Options.User);
        if (Options.Password is not null) request.Headers.Add("X-ClickHouse-Key", Options.Password);
        return request;
    }

    private Uri Url(IReadOnlyDictionary<string, string>? settings, IReadOnlyList<SqlParameterSpec>? parameters)
    {
        var sb = new StringBuilder(Options.Endpoint.GetLeftPart(UriPartial.Path).TrimEnd('/')).Append("/?database=")
            .Append(Uri.EscapeDataString(Options.Database));
        if (settings is not null)
            foreach (var (k, v) in settings) sb.Append('&').Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(v));
        if (parameters is not null)
            foreach (var p in parameters)
                sb.Append("&param_").Append(p.Name).Append('=').Append(Uri.EscapeDataString(ClickHouseValues.Format(p.Value)));
        return new Uri(sb.ToString());
    }

    internal static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        throw Error(text, (int)response.StatusCode);
    }

    internal static ClickHouseException Error(string text, int status = 0)
    {
        var code = 0;
        if (text.StartsWith("Code: ", StringComparison.Ordinal))
        {
            var end = text.IndexOf('.', 6);
            if (end > 6) _ = int.TryParse(text.AsSpan(6, end - 6), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out code);
        }
        var message = text.Length > 2000 ? text[..2000] : text;
        return new ClickHouseException(status > 0 ? $"ClickHouse HTTP {status}: {message.Trim()}" : message.Trim(), code);
    }
}
