using System.Globalization;
using Keel.AspNetCore.Import;
using Keel.Data.Postgres.Import;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Export;
using Keel.Runtime.I18n;
using Keel.Runtime.Import;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Keel.AspNetCore.Http;

/// <summary>
/// <c>POST /api/imports/{importId}/preview</c> (mapping and options) and <c>POST /api/imports/{importId}/commit</c>
/// (<c>{"mode","hash","reason"}</c>) stream <c>text/event-stream</c> (<see cref="ImportStream"/>); everything that can be refused — job state
/// (409), mapping (400 / 403), file limits (400), rate (429) — is answered as a problem before the stream starts. <c>GET …/rows</c> pages the
/// previewed rows with their original cell texts; <c>GET …/errors</c> downloads the rows with errors plus a translated "Errors" column.
/// </summary>
internal static partial class ImportRunEndpoints
{
    public static async Task PreviewAsync(KeelCall call)
    {
        var options = ImportFiles.Options(call);
        var (job, entity) = await ImportFiles.RequireJobAsync(call);
        ImportEndpoints.RequireOpen(job);
        ImportMappingRequest mapping;
        using (var body = await call.ReadBodyAsync()) mapping = ImportMappingRequest.Parse(body.WrittenSpan);
        var sheet = await ImportFiles.LoadJobAsync(call, job, call.Aborted);
        var plan = ImportPlan.Build(call, entity, sheet, mapping, csv: job.Format == (short)ImportFileFormat.Csv);
        var hash = ImportMappingRequest.Hash(job.Sha256, entity.Id, job.Parse, plan.Canonical);
        using var lease = Enter(call, options);
        var store = new PgImportStore(call.Runtime.Postgres.DataSource);
        if (!await store.BeginPreviewAsync(call.Context, job.Id, options.MaxPreviewsPerImport, call.Aborted))
        {
            var now = await store.GetOwnAsync(call.Context, job.Id, call.Aborted) ?? throw new KeelNotFoundException();
            ImportEndpoints.RequireOpen(now);
            throw ImportFiles.TooMany(call, ImportMessageCodes.TooManyPreviews, 3600);
        }
        using var timeout = Timeout(call, options);
        await plan.ScanAsync(call, sheet, timeout.Token);
        var stream = new ImportStream(call.Http);
        var runner = new ImportRunner(call, plan, job, ImportMode.Preview, stream, null, null);
        await RunAsync(call, stream, plan, ImportMode.Preview, timeout.Token, async ct =>
        {
            await runner.RunAsync(ct);
            await store.SavePreviewAsync(call.Context, job.Id, hash, runner.Report.ToJson(), CancellationToken.None);
            await stream.SendAsync("result", w =>
            {
                w.WriteString("status", "previewed");
                w.WriteString("hash", hash);
                runner.Report.WriteSummary(w);
                runner.Report.WriteWarnings(w);
            }, ct);
        });
    }

    public static async Task CommitAsync(KeelCall call)
    {
        var options = ImportFiles.Options(call);
        var (job, entity) = await ImportFiles.RequireJobAsync(call);
        ImportCommitRequest request;
        using (var body = await call.ReadBodyAsync()) request = ImportCommitRequest.Parse(body.WrittenSpan);
        ImportEndpoints.RequireOpen(job);
        if (job.Status != ImportStatus.Previewed) throw ImportEndpoints.Conflict(ImportMessageCodes.PreviewRequired);
        using var lease = Enter(call, options);
        var store = new PgImportStore(call.Runtime.Postgres.DataSource);
        var claimed = await store.ClaimCommitAsync(call.Context, job.Id, request.Hash, options.PreviewMaxAge, call.Aborted);
        if (claimed is null)
        {
            var now = await store.GetOwnAsync(call.Context, job.Id, call.Aborted) ?? throw new KeelNotFoundException();
            ImportEndpoints.RequireOpen(now);
            throw ImportEndpoints.Conflict(now.Status == ImportStatus.Previewed ? ImportMessageCodes.PreviewStale : ImportMessageCodes.PreviewRequired);
        }
        var mode = request.AllOrNothing ? ImportMode.AllOrNothing : ImportMode.ValidOnly;
        var finished = false;
        try
        {
            var preview = ImportReport.Parse(claimed);
            if (mode == ImportMode.AllOrNothing)
            {
                KeelImportException? refused = null;
                if (preview.Status.Any(c => RowStatus.IsProblem(c))) refused = KeelImportException.Bad(ImportMessageCodes.HasErrors);
                else if (preview.Status.Length > options.Limits.MaxAtomicRows)
                    refused = KeelImportException.Bad(ImportMessageCodes.TooManyRowsAtomic, ("max", options.Limits.MaxAtomicRows.ToString(CultureInfo.InvariantCulture)));
                if (refused is not null)
                {
                    await store.FinishAsync(call.Context, job.Id, ImportStatus.Previewed, null, null, CancellationToken.None);
                    finished = true;
                    throw refused;
                }
            }
            var mapping = ImportMappingRequest.Parse(System.Text.Encoding.UTF8.GetBytes(preview.Mapping ?? throw ImportEndpoints.Conflict(ImportMessageCodes.PreviewRequired)));
            var sheet = await ImportFiles.LoadJobAsync(call, job, call.Aborted);
            var plan = ImportPlan.Build(call, entity, sheet, mapping, csv: job.Format == (short)ImportFileFormat.Csv);
            if (ImportMappingRequest.Hash(job.Sha256, entity.Id, job.Parse, plan.Canonical) != request.Hash)
                throw ImportEndpoints.Conflict(ImportMessageCodes.PreviewStale);
            using var timeout = Timeout(call, options);
            await plan.ScanAsync(call, sheet, timeout.Token);
            var stream = new ImportStream(call.Http);
            var runner = new ImportRunner(call, plan, job, mode, stream, preview, request.Reason);
            await RunAsync(call, stream, plan, mode, timeout.Token, async ct =>
            {
                await runner.RunAsync(ct);
                var status = runner.RolledBack ? "rolledBack" : "committed";
                var result = runner.Result(status);
                await store.FinishAsync(call.Context, job.Id, runner.RolledBack ? ImportStatus.Previewed : ImportStatus.Committed,
                    runner.Report.ToJson(), result.ToJson(), CancellationToken.None);
                finished = true;
                if (!runner.RolledBack) LogCommitted(call.Runtime.Logger, job.Id, entity.Id, call.User.UserId, result.Created, result.Updated, result.Failed);
                await stream.SendAsync("result", w =>
                {
                    result.Write(w);
                    runner.Report.WriteSummary(w);
                    runner.Report.WriteWarnings(w);
                }, ct);
            });
        }
        finally
        {
            if (!finished)
            {
                await store.FinishAsync(call.Context, job.Id, ImportStatus.Interrupted, null, null, CancellationToken.None);
                LogInterrupted(call.Runtime.Logger, job.Id, entity.Id, call.User.UserId);
            }
        }
    }

    public static async Task RowsAsync(KeelCall call)
    {
        var (job, _) = await ImportFiles.RequireJobAsync(call);
        var report = job.Report is { } text ? ImportReport.Parse(text) : throw new KeelNotFoundException();
        var query = call.Http.Request.Query;
        char? filter = query["status"].ToString() switch
        {
            "" or "all" => null,
            var s => RowStatus.Parse(s) ?? throw new KeelQueryException("Unknown 'status'."),
        };
        var skip = Int(query["skip"].ToString(), 0, 0, int.MaxValue, "skip");
        var take = Int(query["take"].ToString(), 100, 1, 500, "take");
        var sheet = await ImportFiles.LoadJobAsync(call, job, call.Aborted);
        bool Matches(char c) => filter is null || c == filter || (filter == RowStatus.Error && c == RowStatus.Failed);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteNumber("total", report.Status.Count(Matches));
        w.WriteStartArray("columns");
        for (var i = 0; i < sheet.Headers.Length; i++)
        {
            w.WriteStartObject();
            w.WriteNumber("index", i);
            w.WriteString("header", sheet.Headers[i]);
            if (report.Columns.Find(c => c.Index == i) is { } mapped) w.WriteString("member", mapped.Member);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("rows");
        var seen = 0;
        for (var ordinal = 0; ordinal < report.Status.Length && ordinal < sheet.Rows.Count; ordinal++)
        {
            if (!Matches(report.Status[ordinal]) || seen++ < skip) continue;
            if (seen > skip + take) break;
            var row = sheet.Rows[ordinal];
            w.WriteStartObject();
            w.WriteNumber("row", row.Number);
            w.WriteString("status", RowStatus.Name(report.Status[ordinal]));
            w.WriteStartArray("cells");
            for (var i = 0; i < sheet.Headers.Length; i++) w.WriteStringValue(row[i].Display);
            w.WriteEndArray();
            if (report.Errors.TryGetValue(row.Number, out var messages) && messages.Messages.Count > 0)
            {
                w.WriteStartObject("errors");
                foreach (var (column, list) in messages.Messages)
                {
                    w.WriteStartArray(column);
                    foreach (var m in list) w.WriteStringValue(m);
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task ErrorsAsync(KeelCall call)
    {
        var (job, entity) = await ImportFiles.RequireJobAsync(call);
        var report = job.Report is { } text ? ImportReport.Parse(text) : throw new KeelNotFoundException();
        var format = call.Http.Request.Query["format"].ToString() switch
        {
            "" or "xlsx" => "xlsx",
            "csv" => "csv",
            _ => throw new KeelQueryException("'format' must be 'csv' or 'xlsx'."),
        };
        var sheet = await ImportFiles.LoadJobAsync(call, job, call.Aborted);
        var errorsHeader = ImportPlan.Message(call, ImportMessageCodes.ErrorsColumn);
        var columns = sheet.Headers.Select(h => new ExportColumn(h, DataType.String, null)).Append(new ExportColumn(errorsHeader, DataType.String, null)).ToList();
        var rows = new List<string[]>();
        for (var ordinal = 0; ordinal < report.Status.Length && ordinal < sheet.Rows.Count; ordinal++)
        {
            if (!RowStatus.IsProblem(report.Status[ordinal])) continue;
            var row = sheet.Rows[ordinal];
            var cells = new string[columns.Count];
            for (var i = 0; i < sheet.Headers.Length; i++) cells[i] = row[i].Display;
            var parts = new List<string>();
            if (report.Errors.TryGetValue(row.Number, out var messages))
                foreach (var (column, list) in messages.Messages)
                {
                    var prefix = int.TryParse(column, NumberStyles.None, CultureInfo.InvariantCulture, out var c) && c < sheet.Headers.Length
                        && sheet.Headers[c].Length > 0 ? sheet.Headers[c] + ": " : "";
                    parts.AddRange(list.Select(m => prefix + m));
                }
            cells[^1] = string.Join("; ", parts);
            rows.Add(cells);
        }
        var baseName = Path.GetFileNameWithoutExtension(job.FileName);
        var delimiter = sheet.Delimiter is ';' ? ';' : ',';
        await ImportEndpoints.WriteFileAsync(call, format, delimiter, call.Text.Entity(entity), (baseName.Length > 0 ? baseName : "import") + "-errors." + format,
            columns, rows);
    }

    private static int Int(string text, int value, int min, int max, string name)
    {
        if (text.Length == 0) return value;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var v) || v < min || v > max)
            throw new KeelQueryException($"'{name}' must be an integer between {min} and {max}.");
        return v;
    }

    private static IDisposable Enter(KeelCall call, KeelImportOptions options) =>
        call.Http.RequestServices.GetRequiredService<ImportGate>().TryEnter(call.User.TenantId, call.User.UserId, options.MaxConcurrent)
            ?? throw ImportFiles.TooMany(call, ImportMessageCodes.Concurrent, 10);

    /// <summary>The run's token: the request plus <c>Keel:Import:MaxDurationSeconds</c>.</summary>
    private static CancellationTokenSource Timeout(KeelCall call, KeelImportOptions options)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(call.Aborted);
        cts.CancelAfter(options.MaxDuration);
        return cts;
    }

    /// <summary>Starts the stream and runs <paramref name="body"/>; a failure after the start becomes an <c>error</c> event.</summary>
    private static async Task RunAsync(KeelCall call, ImportStream stream, ImportPlan plan, ImportMode mode, CancellationToken ct, Func<CancellationToken, Task> body)
    {
        call.Activity?.SetTag("keel.import.rows", plan.Rows.Count);
        call.Activity?.SetTag("keel.import.mode", ImportRunner.ModeName(mode));
        await stream.StartAsync(ct);
        await stream.SendAsync("start", w =>
        {
            w.WriteNumber("total", plan.Rows.Count);
            w.WriteNumber("batchSize", call.Runtime.Options.Import.BatchSize);
            w.WriteString("mode", ImportRunner.ModeName(mode));
        }, ct);
        try
        {
            await body(ct);
        }
        catch (OperationCanceledException) when (call.Aborted.IsCancellationRequested)
        {
            throw; // the client went away: nothing to send
        }
        catch (Exception ex)
        {
            var (status, code, detail) = ex switch
            {
                KeelException k => (k.StatusCode, k.Code, KeelProblem.Localize(k, call.Text, call.Runtime.Registry)),
                OperationCanceledException => (503, "timeout", KeelTimeoutException.DefaultMessage),
                _ when Keel.Data.Postgres.PgErrors.IsTimeout(ex) => (503, "timeout", KeelTimeoutException.DefaultMessage),
                _ => (500, null, "An unexpected error occurred."),
            };
            if (status >= 500 && code is null) LogFailed(call.Runtime.Logger, plan.Entity.Id, ex);
            await stream.SendAsync("error", w =>
            {
                w.WriteNumber("status", status);
                if (code is not null) w.WriteString("code", code);
                w.WriteString("detail", detail);
                w.WriteString("traceId", KeelProblem.TraceId(call.Http));
            }, CancellationToken.None);
        }
    }

    [LoggerMessage(EventId = 100, Level = LogLevel.Information,
        Message = "Import {ImportId} into {EntityId} committed by {UserId}: {Created} created, {Updated} updated, {Failed} failed.")]
    private static partial void LogCommitted(ILogger logger, Guid importId, string entityId, Guid userId, int created, int updated, int failed);

    [LoggerMessage(EventId = 101, Level = LogLevel.Warning, Message = "Import {ImportId} into {EntityId} by {UserId} was interrupted.")]
    private static partial void LogInterrupted(ILogger logger, Guid importId, string entityId, Guid userId);

    [LoggerMessage(EventId = 104, Level = LogLevel.Error, Message = "Import run into {EntityId} failed.")]
    private static partial void LogFailed(ILogger logger, string entityId, Exception exception);
}
