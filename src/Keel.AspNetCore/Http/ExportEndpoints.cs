using System.Text;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Export;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Http;

/// <summary>
/// <c>POST /api/data/{entityId}/export?format=csv|xlsx[&amp;tz=Europe/Istanbul][&amp;delimiter=comma|semicolon][&amp;decimal=point|comma]</c> with a
/// <c>QueryRequest</c> body (filter, sort, select — the list's current view and variant state). Everything that can fail runs before
/// the response starts: entity and capability (<c>DenyExport</c> ⇒ 403), compilation with the caller's permissions (unknown, unreadable
/// and Sensitive fields ⇒ the same 400 as <c>/query</c>), the bounded count probe (over <c>Keel:Export:MaxRows</c> ⇒ 400
/// <c>export.tooManyRows</c>) and the statement itself (own timeout, <c>Keel:Export:StatementTimeout</c>). Rows then stream: CSV directly
/// (UTF-8 BOM, CRLF, formula guard), XLSX through a temporary file (typed string cells, never formulas). A failure after the response
/// started aborts the connection, so a client never keeps a silently truncated file. Timestamps (and the file name's) are written in
/// <c>tz</c>, default the caller's viewer zone; CSV decimals use <c>decimal</c> (default: comma with the semicolon delimiter, else point).
/// </summary>
internal static class ExportEndpoints
{
    public const string CsvType = "text/csv; charset=utf-8";
    public const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static async Task ExportAsync(KeelCall call)
    {
        var entity = call.Entity();
        if (entity.Kind != EntityKind.Entity) throw new KeelQueryException($"'{entity.Caption}' is telemetry: export is not supported.");
        var permissions = call.Permissions.For(entity);
        if (!call.Permissions.CanExport(entity)) throw KeelForbiddenException.For(MessageCodes.ForbiddenExport, entity);
        var query = call.Http.Request.Query;
        var format = query["format"].ToString() switch
        {
            "csv" or "" => "csv",
            "xlsx" => "xlsx",
            _ => throw new KeelQueryException("'format' must be 'csv' or 'xlsx'."),
        };
        var tz = query["tz"].ToString();
        var zone = tz.Length == 0 ? call.ViewerZone : ExportValues.FindZone(tz) ?? throw new KeelQueryException("Unknown time zone in 'tz'.");
        var delimiter = query["delimiter"].ToString() switch
        {
            "" or "comma" => ',',
            "semicolon" => ';',
            _ => throw new KeelQueryException("'delimiter' must be 'comma' or 'semicolon'."),
        };
        var decimalComma = query["decimal"].ToString() switch
        {
            "" => delimiter == ';',
            "comma" => true,
            "point" => false,
            _ => throw new KeelQueryException("'decimal' must be 'point' or 'comma'."),
        };
        using var body = await call.ReadBodyAsync();
        var request = QueryRequestJson.Parse(body.WrittenSpan);
        call.UseAnchorZone(request.TimeZone);
        call.UseZoneMode(request.ZoneMode, request.TimeZone is not null);
        await call.UseObjectSetsAsync(request.Filter);
        var options = call.Runtime.Options;
        var postgres = call.Runtime.Postgres;
        var spec = postgres.Compiler.BuildExport(entity, request, permissions, call.Context, options.ExportMaxRows, options.ExportIncludeSensitive);
        var count = await postgres.ReadRowsAsync(spec.Count, call.Context, call.Aborted);
        if (count.Count > 0 && count[0][0].AsInt64 > options.ExportMaxRows) throw new KeelExportLimitException(options.ExportMaxRows)
            {
                Args = [new("max", options.ExportMaxRows.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            };

        using var span = KeelInstrumentation.Source.StartActivity("keel export");
        span?.SetTag("keel.export.format", format);
        // Header captions in the caller's locale (member captions of this entity; reference columns use their member's caption).
        var translated = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var m in entity.Members) translated.TryAdd(m.Caption, call.Text.Member(m));
        var columns = spec.Rows.Columns.Select((c, i) => new ExportColumn(translated.GetValueOrDefault(spec.Captions[i], spec.Captions[i]), c.DataType, c.Member)).ToList();
        await using var reader = await postgres.OpenRowsAsync(spec.Rows, call.Context, options.ExportStatementTimeout, call.Aborted);
        var http = call.Http;
        var fileName = call.Text.Entity(entity) + "-" + TimeZoneInfo.ConvertTime(call.Context.Now, zone).ToString("yyyyMMdd-HHmm",
            System.Globalization.CultureInfo.InvariantCulture) + "." + format;
        var rows = 0;
        var row = new TypedValue[columns.Count];
        if (format == "csv")
        {
            Headers(http, CsvType, fileName);
            await using var sink = new CsvRowSink(http.Response.Body, zone, delimiter, decimalComma);
            await sink.StartAsync(columns, call.Aborted);
            while (await reader.ReadAsync(row, call.Aborted) && rows < options.ExportMaxRows)
            {
                await sink.WriteRowAsync(row, call.Aborted);
                rows++;
            }
            await sink.CompleteAsync(call.Aborted);
        }
        else
        {
            await using var file = Keel.Runtime.Files.PrivateTempFile.Create("keel-export-", ".xlsx"); // 0600, deleted on close
            await using (var sink = new XlsxRowSink(file, zone, call.Text.Entity(entity)))
            {
                await sink.StartAsync(columns, call.Aborted);
                while (await reader.ReadAsync(row, call.Aborted) && rows < options.ExportMaxRows)
                {
                    await sink.WriteRowAsync(row, call.Aborted);
                    rows++;
                }
                await sink.CompleteAsync(call.Aborted);
            }
            Headers(http, XlsxType, fileName);
            http.Response.ContentLength = file.Length;
            file.Position = 0;
            await file.CopyToAsync(http.Response.Body, 64 * 1024, call.Aborted);
        }
        span?.SetTag("keel.export.rows", rows);
        if (KeelInstrumentation.ExportRows.Enabled)
            KeelInstrumentation.ExportRows.Record(rows, new(KeelInstrumentation.EntityTag, entity.Id), new("keel.export.format", format));
    }

    private static void Headers(HttpContext http, string contentType, string fileName)
    {
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = contentType;
        http.Response.Headers.ContentDisposition = ContentDisposition(fileName);
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
    }

    /// <summary>RFC 6266 / 5987: an ASCII fallback <c>filename</c> and the UTF-8 <c>filename*</c>; the name keeps letters, digits, space, <c>_ . -</c>.</summary>
    public static string ContentDisposition(string fileName)
    {
        var clean = new StringBuilder(fileName.Length);
        foreach (var c in fileName) clean.Append(char.IsLetterOrDigit(c) || c is ' ' or '_' or '.' or '-' ? c : '_');
        var name = clean.ToString();
        var ascii = new StringBuilder(name.Length);
        foreach (var c in name) ascii.Append(c < 128 ? c : '_');
        return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(name)}";
    }
}
