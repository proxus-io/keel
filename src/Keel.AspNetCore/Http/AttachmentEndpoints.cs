using System.Text.Json;
using Keel.AspNetCore.Files;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Files;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Files;
using Keel.Runtime.I18n;
using Keel.Runtime.Sql;
using Keel.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Attachments of <c>[Attachments]</c> entities under <c>/api/data/{entityId}/{id}/attachments</c>:
/// <list type="bullet">
/// <item><c>GET</c>: <c>{"items":[{"id","fileName","contentType","size","sha256","createdAt","createdBy":{"id","name"}}],"canChange","maxCount","maxBytes","accept"}</c>.</item>
/// <item><c>POST</c>: raw body upload (Content-Type is a hint, <c>X-File-Name</c> percent-encoded UTF-8) → 201 with the item. Needs write
/// on the object (403 when it is readable only); the size limit is enforced up front and while streaming (413), the type is sniffed from
/// the bytes and must satisfy the entity's and the host's Accept lists (400 <c>keel.file.type</c>), the scanner decides, and the count is
/// re-checked under the owner's row lock (400 <c>keel.attachment.limit</c>).</item>
/// <item><c>GET …/{attachmentId}</c>: the bytes (<c>attachment</c>, <c>application/octet-stream</c>; raster images inline with <c>?inline=1</c>).</item>
/// <item><c>DELETE …/{attachmentId}</c>: 204; needs write on the object.</item>
/// </list>
/// Unknown entity, entity without attachments, attachments denied (<c>DenyAttachments</c>), missing / unreadable / foreign-tenant owner and
/// unknown attachment ids are the same 404 (no existence oracle). Adding and removing is audited on the owner and sent as a live change.
/// </summary>
internal static class AttachmentEndpoints
{
    public static async Task ListAsync(KeelCall call)
    {
        var (entity, id, canWrite) = await RequireOwnerAsync(call);
        var attachments = entity.Attachments!;
        var options = call.Runtime.Options;
        var items = await new PgAttachmentStore(call.Runtime.Postgres.DataSource).ListAsync(call.Context, entity.Id, id, call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var item in items) WriteItem(w, item);
        w.WriteEndArray();
        w.WriteBoolean("canChange", canWrite);
        w.WriteNumber("maxCount", options.Attachments.MaxCountOf(attachments));
        w.WriteNumber("maxBytes", options.Attachments.MaxBytesOf(attachments, options.FilesHardMaxBytes));
        w.WriteStartArray("accept");
        foreach (var a in options.Attachments.AcceptOf(attachments)) w.WriteStringValue(a);
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task UploadAsync(KeelCall call)
    {
        var (entity, id, canWrite) = await RequireOwnerAsync(call);
        if (!canWrite) throw KeelForbiddenException.For(MessageCodes.ForbiddenWrite, entity);
        var attachments = entity.Attachments!;
        var options = call.Runtime.Options;
        var maxBytes = options.Attachments.MaxBytesOf(attachments, options.FilesHardMaxBytes);
        var maxCount = options.Attachments.MaxCountOf(attachments);
        var request = call.Http.Request;
        if (request.ContentLength > maxBytes) throw new KeelFileTooLargeException(maxBytes);
        var store = new PgAttachmentStore(call.Runtime.Postgres.DataSource);
        if (await store.CountAsync(call.Context, entity.Id, id, call.Aborted) >= maxCount) throw KeelSession.AttachmentLimit(maxCount);
        if (call.Http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = maxBytes;
        var fileName = FileNames.Sanitize(FileEndpoints.DecodeName(request.Headers[FileEndpoints.FileNameHeader].ToString()));

        var services = call.Http.RequestServices;
        var blobs = services.GetRequiredService<IBlobStore>();
        var key = new BlobKey(call.User.TenantId, Guid.CreateVersion7());
        BlobWritten written;
        try
        {
            written = await blobs.PutAsync(key, request.Body, maxBytes, call.Aborted);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw new KeelFileTooLargeException(maxBytes);
        }
        var stored = false;
        try
        {
            if (written.Size == 0) throw new KeelQueryException("Empty body.");
            var header = await FileEndpoints.ReadHeaderAsync(blobs, key, call.Aborted);
            var own = attachments.Accept;
            var host = options.Attachments.Accept;
            var contentType = ContentSniffer.Resolve(header, request.ContentType, [.. own, .. host], image: false)!;
            if (!ContentSniffer.Accepts(own, contentType, fileName) || !ContentSniffer.Accepts(host, contentType, fileName))
                throw new KeelQueryException(MessageCodes.Template(MessageCodes.FileType)) { Code = MessageCodes.FileType };
            var facts = new FileFacts(fileName, contentType, written.Size, written.Sha256);
            FileScanResult scan;
            await using (var content = await blobs.OpenReadAsync(key, call.Aborted) ?? throw new InvalidOperationException("The stored blob vanished."))
                scan = await services.GetRequiredService<IFileScanner>().ScanAsync(key, content, facts, call.Aborted);
            if (scan == FileScanResult.Infected || (options.FilesRequireScan && scan != FileScanResult.Clean))
                throw new KeelQueryException(MessageCodes.Template(MessageCodes.FileRejected)) { Code = MessageCodes.FileRejected };

            StoredAttachment item;
            await using (var session = call.OpenSession())
            {
                var owner = await session.LoadAsync(entity, id, Operations.Write, forUpdate: true, [], call.Aborted)
                    ?? throw new KeelNotFoundException(); // deleted or changed out of the caller's write scope meanwhile
                item = await session.AddAttachmentAsync(owner, new NewFile(key.FileId, fileName, contentType, written.Size, written.Sha256, (short)scan),
                    maxCount, call.Aborted);
                await session.CommitAsync(call.Aborted);
            }
            stored = true;
            await using var response = new JsonResponse();
            WriteItem(response.Writer, item);
            call.Http.Response.Headers.Location = $"{request.PathBase}{request.Path}/{item.Id:D}";
            DataEndpoints.NoStore(call.Http);
            await response.SendAsync(call.Http, StatusCodes.Status201Created);
        }
        finally
        {
            if (!stored) await blobs.DeleteAsync(key, CancellationToken.None);
        }
    }

    public static async Task DownloadAsync(KeelCall call)
    {
        var (entity, id, _) = await RequireOwnerAsync(call);
        var item = await new PgAttachmentStore(call.Runtime.Postgres.DataSource).GetAsync(call.Context, entity.Id, id, AttachmentId(call), call.Aborted)
            ?? throw new KeelNotFoundException();
        await FileEndpoints.SendBlobAsync(call, item.Id, item.FileName, item.ContentType, item.Size, item.Sha256, allowInline: true);
    }

    public static async Task DeleteAsync(KeelCall call)
    {
        var (entity, id, canWrite) = await RequireOwnerAsync(call);
        var attachmentId = AttachmentId(call);
        if (!canWrite) throw KeelForbiddenException.For(MessageCodes.ForbiddenWrite, entity);
        await using (var session = call.OpenSession())
        {
            var owner = await session.LoadAsync(entity, id, Operations.Write, forUpdate: true, [], call.Aborted) ?? throw new KeelNotFoundException();
            _ = await session.RemoveAttachmentAsync(owner, attachmentId, call.Aborted) ?? throw new KeelNotFoundException();
            await session.CommitAsync(call.Aborted);
        }
        if (call.Runtime.Journal.Routes.Of(FileTopics.Detached).Count > 0) call.Runtime.Journal.Signal.Pulse();
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    /// <summary>
    /// The owner object: its entity must have attachments that the caller may see, and the object must exist and be readable by the caller
    /// (read predicate, tenant) — every miss is the same 404. Returns whether the caller may change it (write predicate).
    /// </summary>
    private static async Task<(EntityDescriptor Entity, Guid Id, bool CanWrite)> RequireOwnerAsync(KeelCall call)
    {
        if (!call.Runtime.Options.Attachments.Enabled) throw new KeelNotFoundException();
        var entity = DataEndpoints.RequireEntity(call);
        if (entity.Attachments is null || !call.Permissions.CanReadAttachments(entity)) throw new KeelNotFoundException();
        call.Describe(Runtime.Diagnostics.KeelInstrumentation.EntityTag, entity.Id);
        var id = call.ObjectId();
        var postgres = call.Runtime.Postgres;
        var p = call.Permissions.For(entity);
        var spec = postgres.Compiler.BuildGetById(entity, id, p, call.Context);
        var rows = await postgres.ReadRowsAsync(spec, call.Context, call.Aborted);
        if (rows.Count == 0) throw new KeelNotFoundException();
        var canWrite = false;
        for (var i = 0; i < spec.Columns.Count; i++)
            if (spec.Columns[i] is { Kind: SqlColumnKind.Capability, Name: SqlCompiler.CanWriteColumn }) canWrite = rows[0][i].AsBoolean;
        return (entity, id, canWrite && p.CanWrite);
    }

    private static Guid AttachmentId(KeelCall call) =>
        call.Http.Request.RouteValues["attachmentId"] is string s && Guid.TryParse(s, out var id) ? id : throw new KeelNotFoundException();

    private static void WriteItem(Utf8JsonWriter w, StoredAttachment item)
    {
        w.WriteStartObject();
        w.WriteString("id", item.Id);
        w.WriteString("fileName", item.FileName);
        w.WriteString("contentType", item.ContentType);
        w.WriteNumber("size", item.Size);
        w.WriteString("sha256", Convert.ToHexStringLower(item.Sha256));
        w.WriteString("createdAt", item.CreatedAt);
        w.WriteStartObject("createdBy");
        w.WriteString("id", item.CreatedBy);
        w.WriteString("name", item.CreatedByName);
        w.WriteEndObject();
        w.WriteEndObject();
    }
}
