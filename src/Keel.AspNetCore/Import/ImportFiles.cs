using Keel.AspNetCore.Http;
using Keel.Data.Postgres.Import;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Files;
using Keel.Runtime.I18n;
using Keel.Runtime.Import;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Import;

/// <summary>
/// A parsed sheet held in memory (bounded by <c>MaxBytes</c>, <c>MaxRows</c>, <c>MaxColumns</c> and <c>MaxCellChars</c>): the header texts and
/// every non-empty data row after the header row, plus what the reader detected (CSV encoding and delimiter).
/// </summary>
internal sealed record LoadedSheet(IReadOnlyList<string> Sheets, int Sheet, int HeaderRow, string[] Headers, List<TabularRow> Rows,
    bool Date1904, string? Encoding, char? Delimiter)
{
    /// <summary>The parse settings that reproduce this sheet exactly (detected encoding and delimiter made explicit).</summary>
    public ImportParseSettings Settings => new(Sheet, HeaderRow, Delimiter is { } d ? ImportFormat.DelimiterName(d) : null, Encoding);
}

/// <summary>Opening, parsing and authorizing import jobs (shared by every import endpoint).</summary>
internal static class ImportFiles
{
    /// <summary>Parses the whole sheet; the header is the first non-empty row at or after <see cref="ImportParseSettings.HeaderRow"/>.</summary>
    public static async Task<LoadedSheet> LoadAsync(Stream seekable, ImportFileFormat format, ImportParseSettings settings, ImportLimits limits,
        string locale, bool requireRows, CancellationToken ct)
    {
        var options = new TabularOptions(settings.Sheet, settings.HeaderRow, ImportFormat.ParseDelimiter(settings.Delimiter), settings.Encoding, locale);
        await using var reader = await TabularReaders.OpenAsync(seekable, format, options, limits, ct);
        TabularRow? header = null;
        var rows = new List<TabularRow>();
        while (await reader.ReadAsync(ct) is { } row)
        {
            if (header is null)
            {
                if (row.Number >= settings.HeaderRow) header = row;
                continue;
            }
            if (rows.Count >= limits.MaxRows)
                throw KeelImportException.Bad(ImportMessageCodes.TooManyRows, ("max", limits.MaxRows.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            rows.Add(row);
        }
        if (header is null || (requireRows && rows.Count == 0)) throw KeelImportException.Bad(ImportMessageCodes.Empty);
        var width = header.Cells.Length;
        foreach (var r in rows) width = Math.Max(width, r.Cells.Length);
        var headers = new string[width];
        for (var i = 0; i < width; i++) headers[i] = header[i].Display.Trim();
        return new LoadedSheet(reader.Sheets, settings.Sheet, settings.HeaderRow, headers, rows, reader.Date1904, reader.Encoding, reader.Delimiter);
    }

    /// <summary>The stored upload as a seekable stream (copied to a private temporary file when the blob store streams).</summary>
    public static async Task<Stream> OpenAsync(IBlobStore blobs, BlobKey key, CancellationToken ct)
    {
        var stream = await blobs.OpenReadAsync(key, ct) ?? throw new KeelNotFoundException();
        if (stream.CanSeek) return stream;
        await using (stream)
        {
            var copy = PrivateTempFile.Create("keel-import-", ".bin");
            await stream.CopyToAsync(copy, 64 * 1024, ct);
            copy.Position = 0;
            return copy;
        }
    }

    /// <summary>Loads the job's sheet with its stored parse settings.</summary>
    public static async Task<LoadedSheet> LoadJobAsync(KeelCall call, ImportJob job, CancellationToken ct)
    {
        var blobs = call.Http.RequestServices.GetRequiredService<IBlobStore>();
        await using var stream = await OpenAsync(blobs, new BlobKey(call.User.TenantId, job.Id), ct);
        var settings = ImportParseSettings.Parse(System.Text.Encoding.UTF8.GetBytes(job.Parse));
        return await LoadAsync(stream, (ImportFileFormat)job.Format, settings, call.Runtime.Options.Import.Limits, call.Locale, false, ct);
    }

    /// <summary>404 while import is disabled (<c>Keel:Import:Enabled</c>).</summary>
    public static KeelImportOptions Options(KeelCall call) =>
        call.Runtime.Options.Import is { Enabled: true } options ? options : throw new KeelNotFoundException();

    /// <summary>403 <c>keel.forbidden.import</c> unless the caller may import into <paramref name="entity"/> (see <see cref="ImportRules.CanImport"/>).</summary>
    public static void RequireImport(KeelCall call, EntityDescriptor entity)
    {
        if (!ImportRules.CanImport(call.Runtime.Registry, call.Permissions, entity))
            throw KeelForbiddenException.For(ImportMessageCodes.Forbidden, entity);
    }

    /// <summary>
    /// The caller's own unexpired job of the <c>{importId}</c> route value and its entity. Missing, another tenant's, another user's and
    /// expired jobs are the same 404; then the import permission is checked again (roles come from the current token).
    /// </summary>
    public static async Task<(ImportJob Job, EntityDescriptor Entity)> RequireJobAsync(KeelCall call)
    {
        Options(call);
        if (call.Http.Request.RouteValues["importId"] is not string s || !Guid.TryParse(s, out var id)) throw new KeelNotFoundException();
        var job = await new PgImportStore(call.Runtime.Postgres.DataSource).GetOwnAsync(call.Context, id, call.Aborted)
            ?? throw new KeelNotFoundException();
        var entity = call.Runtime.Registry.Find(job.EntityId) ?? throw new KeelNotFoundException();
        call.Describe(Runtime.Diagnostics.KeelInstrumentation.EntityTag, entity.Id);
        call.Activity?.SetTag("keel.import.id", job.Id.ToString("D"));
        RequireImport(call, entity);
        return (job, entity);
    }

    /// <summary>429 with <c>Retry-After</c>.</summary>
    public static KeelImportException TooMany(KeelCall call, string code, int retryAfterSeconds)
    {
        call.Http.Response.Headers.RetryAfter = retryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new KeelImportException(StatusCodes.Status429TooManyRequests, code) { RetryAfterSeconds = retryAfterSeconds };
    }

    public static string StatusName(ImportStatus status) => status switch
    {
        ImportStatus.Uploaded => "uploaded",
        ImportStatus.Previewed => "previewed",
        ImportStatus.Committing => "committing",
        ImportStatus.Committed => "committed",
        _ => "interrupted",
    };
}
