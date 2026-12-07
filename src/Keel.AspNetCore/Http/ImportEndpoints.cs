using System.Globalization;
using Keel.AspNetCore.Import;
using Keel.Data.Postgres.Import;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Export;
using Keel.Runtime.Files;
using Keel.Runtime.I18n;
using Keel.Runtime.Import;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Import jobs: <c>POST /api/data/{entityId}/import</c> (raw CSV / XLSX body, <c>X-File-Name</c>) ⇒ 201 inspection;
/// <c>POST /api/imports/{importId}/inspect</c> (parse settings) ⇒ 200 inspection; <c>GET /api/data/{entityId}/import/template</c>;
/// <c>GET /api/imports/{importId}</c>; <c>DELETE /api/imports/{importId}</c>. Every endpoint needs <see cref="ImportRules.CanImport"/>
/// (403 <c>keel.forbidden.import</c>); a job belongs to its uploader (another user's, another tenant's, an expired and a missing job are the
/// same 404). Format, size and parse errors are 400 / 413 before anything is stored. Preview and commit: <see cref="ImportRunEndpoints"/>.
/// </summary>
internal static partial class ImportEndpoints
{
    public static async Task UploadAsync(KeelCall call)
    {
        var options = ImportFiles.Options(call);
        var entity = call.Entity();
        ImportFiles.RequireImport(call, entity);
        var limits = options.Limits;
        var request = call.Http.Request;
        if (request.ContentLength > limits.MaxBytes) throw TooLarge(limits.MaxBytes);
        if (call.Http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = limits.MaxBytes;
        var fileName = FileNames.Sanitize(FileEndpoints.DecodeName(request.Headers[FileEndpoints.FileNameHeader].ToString()));

        var services = call.Http.RequestServices;
        var blobs = services.GetRequiredService<IBlobStore>();
        var store = new PgImportStore(call.Runtime.Postgres.DataSource);
        // Without a dispatcher nobody deletes expired jobs: every upload sweeps the caller's own.
        foreach (var expired in await store.SweepExpiredOwnAsync(call.Context, 20, call.Aborted))
            await blobs.DeleteAsync(new BlobKey(call.User.TenantId, expired), call.Aborted);
        if (await store.CountPendingAsync(call.Context, call.Aborted) >= options.MaxPendingPerUser)
            throw ImportFiles.TooMany(call, ImportMessageCodes.TooManyPending, 60);

        var key = new BlobKey(call.User.TenantId, Guid.CreateVersion7());
        BlobWritten written;
        try
        {
            written = await blobs.PutAsync(key, request.Body, limits.MaxBytes, call.Aborted);
        }
        catch (Exception ex) when (ex is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } or KeelFileTooLargeException)
        {
            throw TooLarge(limits.MaxBytes);
        }
        var stored = false;
        try
        {
            if (written.Size == 0) throw KeelImportException.Bad(ImportMessageCodes.Empty);
            await using var stream = await ImportFiles.OpenAsync(blobs, key, call.Aborted);
            var head = new byte[8];
            var n = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, call.Aborted);
            var format = ImportFormat.Detect(head.AsSpan(0, n));
            stream.Position = 0;
            var facts = new FileFacts(fileName, format == ImportFileFormat.Xlsx ? ExportEndpoints.XlsxType : "text/csv", written.Size, written.Sha256);
            var scan = await services.GetRequiredService<IFileScanner>().ScanAsync(key, stream, facts, call.Aborted);
            if (scan == FileScanResult.Infected || (call.Runtime.Options.FilesRequireScan && scan != FileScanResult.Clean))
                throw new KeelQueryException(MessageCodes.Template(MessageCodes.FileRejected)) { Code = MessageCodes.FileRejected };
            stream.Position = 0;
            var sheet = await ImportFiles.LoadAsync(stream, format, new ImportParseSettings(), limits, call.Locale, requireRows: true, call.Aborted);
            await store.InsertAsync(call.Context, new NewImport(key.FileId, entity.Id, fileName, (short)format, written.Size, written.Sha256,
                sheet.Settings.ToJson()), call.Runtime.Journal.Routes.Of(ImportTopics.Expire), options.Ttl, call.Aborted);
            stored = true;
            if (call.Runtime.Journal.Routes.Of(ImportTopics.Expire).Count > 0) call.Runtime.Journal.Signal.Pulse();
            call.Http.Response.Headers.Location = $"{request.PathBase}/api/imports/{key.FileId:D}";
            await SendInspectionAsync(call, entity, key.FileId, fileName, format, sheet, call.Context.Now + options.Ttl, StatusCodes.Status201Created);
        }
        catch (KeelImportException ex) when (ex.Code is ImportMessageCodes.LimitExceeded or ImportMessageCodes.TooManyRows or ImportMessageCodes.TooManyColumns)
        {
            // Hardening limit hit: the limit and the file size only, never contents.
            LogLimit(call.Runtime.Logger, entity.Id, call.User.UserId, ex.Code, ex.Args.FirstOrDefault(a => a.Name is "limit" or "max").Value ?? "", written.Size);
            throw;
        }
        finally
        {
            if (!stored) await blobs.DeleteAsync(key, CancellationToken.None);
        }
    }

    public static async Task InspectAsync(KeelCall call)
    {
        var (job, entity) = await ImportFiles.RequireJobAsync(call);
        using var body = await call.ReadBodyAsync();
        var settings = ImportParseSettings.Parse(body.WrittenSpan);
        RequireOpen(job);
        var blobs = call.Http.RequestServices.GetRequiredService<IBlobStore>();
        var format = (ImportFileFormat)job.Format;
        LoadedSheet sheet;
        await using (var stream = await ImportFiles.OpenAsync(blobs, new BlobKey(call.User.TenantId, job.Id), call.Aborted))
            sheet = await ImportFiles.LoadAsync(stream, format, settings, call.Runtime.Options.Import.Limits, call.Locale, requireRows: true, call.Aborted);
        if (!await new PgImportStore(call.Runtime.Postgres.DataSource).SaveParseAsync(call.Context, job.Id, sheet.Settings.ToJson(), call.Aborted))
            throw Conflict(ImportMessageCodes.Busy);
        await SendInspectionAsync(call, entity, job.Id, job.FileName, format, sheet, job.ExpiresAt, StatusCodes.Status200OK);
    }

    /// <summary>
    /// A header-only file: the match member first (the <c>[ImportKey]</c> when readable), then every member the caller may create or write in
    /// member order, captions in the caller's locale. CSV delimiter: <c>;</c> for Turkish, else <c>,</c> (or <c>delimiter=comma|semicolon</c>).
    /// </summary>
    public static async Task TemplateAsync(KeelCall call)
    {
        ImportFiles.Options(call);
        var entity = call.Entity();
        ImportFiles.RequireImport(call, entity);
        var query = call.Http.Request.Query;
        var format = query["format"].ToString() switch
        {
            "" or "xlsx" => "xlsx",
            "csv" => "csv",
            _ => throw new KeelQueryException("'format' must be 'csv' or 'xlsx'."),
        };
        var delimiter = query["delimiter"].ToString() switch
        {
            "" => call.Locale.StartsWith("tr", StringComparison.OrdinalIgnoreCase) ? ';' : ',',
            "comma" => ',',
            "semicolon" => ';',
            _ => throw new KeelQueryException("'delimiter' must be 'comma' or 'semicolon'."),
        };
        var p = call.Permissions.For(entity);
        var members = new List<MemberDescriptor>();
        if (entity.ImportKey is { } key && (p.CanReadMember(key.Index) || ImportRules.Access(p, key).HasFlag(ImportAccess.Create))) members.Add(key);
        members.AddRange(entity.Members.Where(m => !members.Contains(m) && ImportRules.Access(p, m) != ImportAccess.None).OrderBy(m => m.Order));
        var columns = members.Select(m => new ExportColumn(call.Text.Member(m), DataType.String, null)).ToList();
        var fileName = call.Text.Entity(entity) + "-template." + format;
        await WriteFileAsync(call, format, delimiter, call.Text.Entity(entity), fileName, columns, []);
    }

    public static async Task GetAsync(KeelCall call)
    {
        var (job, _) = await ImportFiles.RequireJobAsync(call);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteString("id", job.Id);
        w.WriteString("entity", job.EntityId);
        w.WriteString("fileName", job.FileName);
        w.WriteString("format", ImportFormat.Name((ImportFileFormat)job.Format));
        w.WriteString("status", ImportFiles.StatusName(job.Status));
        w.WriteNumber("previews", job.Previews);
        w.WriteString("createdAt", job.CreatedAt);
        w.WriteString("expiresAt", job.ExpiresAt);
        if (job.Hash is { } hash && job.Status == ImportStatus.Previewed) w.WriteString("hash", hash);
        if (job.Report is { } report)
        {
            var parsed = ImportReport.Parse(report);
            parsed.WriteSummary(w);
            parsed.WriteWarnings(w);
        }
        if (job.Result is { } result)
        {
            w.WritePropertyName("result");
            w.WriteRawValue(result);
        }
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task DeleteAsync(KeelCall call)
    {
        var (job, _) = await ImportFiles.RequireJobAsync(call);
        if (!await new PgImportStore(call.Runtime.Postgres.DataSource).DeleteOwnAsync(call.Context, job.Id, call.Aborted))
            throw Conflict(ImportMessageCodes.Busy);
        await call.Http.RequestServices.GetRequiredService<IBlobStore>().DeleteAsync(new BlobKey(call.User.TenantId, job.Id), CancellationToken.None);
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    /// <summary>409 unless the job can still be inspected or previewed (not committing, not committed).</summary>
    internal static void RequireOpen(ImportJob job)
    {
        if (job.Status == ImportStatus.Committed) throw Conflict(ImportMessageCodes.AlreadyCommitted);
        if (job.Status == ImportStatus.Committing) throw Conflict(ImportMessageCodes.Busy);
    }

    internal static KeelImportException Conflict(string code) => new(StatusCodes.Status409Conflict, code);

    private static KeelImportException TooLarge(long max) =>
        new(StatusCodes.Status413PayloadTooLarge, ImportMessageCodes.TooLarge, [new MessageArg("max", max.ToString(CultureInfo.InvariantCulture))]);

    private static async Task SendInspectionAsync(KeelCall call, EntityDescriptor entity, Guid id, string fileName, ImportFileFormat format,
        LoadedSheet sheet, DateTimeOffset expiresAt, int status)
    {
        await using var response = new JsonResponse();
        ImportInspection.Write(response.Writer, call, entity, id, fileName, format, sheet, expiresAt);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http, status);
    }

    /// <summary>Writes a CSV or XLSX file of text cells (header plus <paramref name="rows"/>; CSV guarded and quoted, XLSX string cells only).</summary>
    internal static async Task WriteFileAsync(KeelCall call, string format, char delimiter, string sheetName, string fileName,
        IReadOnlyList<ExportColumn> columns, IEnumerable<string[]> rows)
    {
        var http = call.Http;
        var values = new Keel.Runtime.Query.TypedValue[columns.Count];
        if (format == "csv")
        {
            Headers(http, ExportEndpoints.CsvType, fileName);
            await using var sink = new CsvRowSink(http.Response.Body, TimeZoneInfo.Utc, delimiter);
            await sink.StartAsync(columns, call.Aborted);
            foreach (var row in rows)
            {
                Fill(values, row);
                await sink.WriteRowAsync(values, call.Aborted);
            }
            await sink.CompleteAsync(call.Aborted);
            return;
        }
        await using var file = PrivateTempFile.Create("keel-import-", ".xlsx");
        await using (var sink = new XlsxRowSink(file, TimeZoneInfo.Utc, sheetName))
        {
            await sink.StartAsync(columns, call.Aborted);
            foreach (var row in rows)
            {
                Fill(values, row);
                await sink.WriteRowAsync(values, call.Aborted);
            }
            await sink.CompleteAsync(call.Aborted);
        }
        Headers(http, ExportEndpoints.XlsxType, fileName);
        http.Response.ContentLength = file.Length;
        file.Position = 0;
        await file.CopyToAsync(http.Response.Body, 64 * 1024, call.Aborted);
    }

    private static void Fill(Keel.Runtime.Query.TypedValue[] values, string[] row)
    {
        for (var i = 0; i < values.Length; i++)
            values[i] = i < row.Length && row[i].Length > 0 ? Keel.Runtime.Query.TypedValue.String(row[i]) : Keel.Runtime.Query.TypedValue.Null(DataType.String);
    }

    private static void Headers(HttpContext http, string contentType, string fileName)
    {
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = contentType;
        http.Response.Headers.ContentDisposition = ExportEndpoints.ContentDisposition(fileName);
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
    }

    [Microsoft.Extensions.Logging.LoggerMessage(EventId = 102, Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "Import upload into {EntityId} by {UserId} refused ({Code} {Limit}); file size {Size} bytes.")]
    private static partial void LogLimit(Microsoft.Extensions.Logging.ILogger logger, string entityId, Guid userId, string code, string limit, long size);
}
