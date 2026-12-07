using Keel.Data.Postgres.Files;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Files;
using Keel.Runtime.I18n;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Http;

/// <summary>
/// File attachments (<see cref="FileAttribute"/> members):
/// <list type="bullet">
/// <item><c>POST /api/files?entity=&amp;member=</c>: raw body (Content-Type is a hint, <c>X-File-Name</c> percent-encoded UTF-8). Needs
/// type-level write or create permission on the member (the owner may not exist yet). The size limit is enforced up front
/// (Content-Length) and while streaming (413); the type is sniffed from the bytes; then the Accept list and the scanner decide.
/// Stores a <i>pending</i> file of the caller → 201 <c>{"id","fileName","contentType","size","sha256"}</c>.</item>
/// <item><c>GET /api/files/{fileId}</c>: the caller's own pending upload (preview before save); anything else 404.</item>
/// <item><c>GET /api/data/{entityId}/{id}/files/{member}[?inline=1]</c>: the attached file of a member; needs read on the object (read
/// predicate) and the member. Missing / unreadable object, unreadable member, empty value, file not attached there: identical 404s.</item>
/// </list>
/// Downloads are <c>attachment</c> + <c>application/octet-stream</c> unless <c>inline=1</c> and the stored (sniffed) type is a raster
/// image; always <c>nosniff</c>, a sandboxing CSP, same-origin CORP and <c>private, no-store</c>.
/// </summary>
internal static class FileEndpoints
{
    public const string FileNameHeader = "X-File-Name";
    private const int MaxFileNameHeader = 2048;

    public static async Task UploadAsync(KeelCall call)
    {
        var query = call.Http.Request.Query;
        var entity = query["entity"].ToString() is { Length: > 0 and <= 256 } entityId ? call.Runtime.Registry.Find(entityId) : null;
        if (entity is not { Kind: EntityKind.Entity } || query["member"].ToString() is not { Length: > 0 and <= 128 } memberName
            || entity.FindMember(memberName) is not { File: { } rules } member)
            throw new KeelNotFoundException();
        call.Describe(Runtime.Diagnostics.KeelInstrumentation.EntityTag, entity.Id);
        var p = call.Permissions.For(entity);
        var canWrite = p.CanWrite && p.CanWriteMember(member.Index);
        var canCreate = p.CanCreate && p.CanCreateMember(member.Index);
        if (!canWrite && !canCreate)
        {
            if (!p.CanReadMember(member.Index)) throw new KeelNotFoundException(); // an invisible member does not exist for the caller
            throw KeelForbiddenException.ForMember(MessageCodes.ForbiddenMember, member);
        }
        var options = call.Runtime.Options;
        var maxBytes = options.FileMaxBytes(rules);
        var request = call.Http.Request;
        if (request.ContentLength > maxBytes) throw new KeelFileTooLargeException(maxBytes);
        if (call.Http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = maxBytes;
        var fileName = FileNames.Sanitize(DecodeName(request.Headers[FileNameHeader].ToString()));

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
            var header = await ReadHeaderAsync(blobs, key, call.Aborted);
            var contentType = ContentSniffer.Resolve(header, request.ContentType, rules.Accept, rules.Image);
            if (contentType is null || !ContentSniffer.Accepts(rules.Accept, contentType, fileName))
                throw new KeelQueryException(MessageCodes.Template(MessageCodes.FileType)) { Code = MessageCodes.FileType };
            var facts = new FileFacts(fileName, contentType, written.Size, written.Sha256);
            FileScanResult scan;
            await using (var content = await blobs.OpenReadAsync(key, call.Aborted) ?? throw new InvalidOperationException("The stored blob vanished."))
                scan = await services.GetRequiredService<IFileScanner>().ScanAsync(key, content, facts, call.Aborted);
            if (scan == FileScanResult.Infected || (options.FilesRequireScan && scan != FileScanResult.Clean))
                throw new KeelQueryException(MessageCodes.Template(MessageCodes.FileRejected)) { Code = MessageCodes.FileRejected };
            var store = new PgFileStore(call.Runtime.Postgres.DataSource);
            await store.InsertPendingAsync(call.Context, new NewFile(key.FileId, fileName, contentType, written.Size, written.Sha256, (short)scan),
                call.Runtime.Journal.Routes.Of(FileTopics.Expire), options.FilesPendingTtl, call.Aborted);
            stored = true;
            if (call.Runtime.Journal.Routes.Of(FileTopics.Expire).Count > 0) call.Runtime.Journal.Signal.Pulse();
            await using var response = new JsonResponse();
            var w = response.Writer;
            w.WriteStartObject();
            w.WriteString("id", key.FileId);
            w.WriteString("fileName", fileName);
            w.WriteString("contentType", contentType);
            w.WriteNumber("size", written.Size);
            w.WriteString("sha256", Convert.ToHexStringLower(written.Sha256));
            w.WriteEndObject();
            call.Http.Response.Headers.Location = $"{request.PathBase}/api/files/{key.FileId:D}";
            DataEndpoints.NoStore(call.Http);
            await response.SendAsync(call.Http, StatusCodes.Status201Created);
        }
        finally
        {
            if (!stored) await blobs.DeleteAsync(key, CancellationToken.None);
        }
    }

    public static async Task PendingAsync(KeelCall call)
    {
        if (call.Http.Request.RouteValues["fileId"] is not string s || !Guid.TryParse(s, out var fileId)) throw new KeelNotFoundException();
        var file = await new PgFileStore(call.Runtime.Postgres.DataSource).GetOwnPendingAsync(call.Context, fileId, call.Aborted)
            ?? throw new KeelNotFoundException();
        await SendAsync(call, file, imageMember: true); // the uploader's own pending file: raster types are sniff-verified at upload
    }

    public static async Task DownloadAsync(KeelCall call)
    {
        var entity = DataEndpoints.RequireEntity(call);
        var id = call.ObjectId();
        var p = call.Permissions.For(entity);
        if (call.Http.Request.RouteValues["member"] is not string name || entity.FindMember(name) is not { File: not null } member
            || !p.CanReadMember(member.Index))
            throw new KeelNotFoundException();
        var postgres = call.Runtime.Postgres;
        var spec = postgres.Compiler.BuildGetForView(entity, id, p, call.Context, []);
        var rows = await postgres.ReadRowsAsync(spec, call.Context, call.Aborted);
        if (rows.Count == 0) throw new KeelNotFoundException();
        TypedValue value = default;
        for (var i = 0; i < spec.Columns.Count; i++)
            if (spec.Columns[i] is { Kind: SqlColumnKind.Member, Member: { } m } && ReferenceEquals(m, member)) value = rows[0][i];
        if (value.IsNull || value.Type != DataType.Guid) throw new KeelNotFoundException();
        var file = await new PgFileStore(postgres.DataSource).GetAttachedAsync(call.Context, value.AsGuid, entity.Id, id, member.Name, call.Aborted)
            ?? throw new KeelNotFoundException();
        await SendAsync(call, file, member.File!.Image);
    }

    /// <summary>Streams a blob with the safe download headers; inline (<c>?inline=1</c>) only for raster images of image members.</summary>
    private static Task SendAsync(KeelCall call, StoredFile file, bool imageMember) =>
        SendBlobAsync(call, file.Id, file.FileName, file.ContentType, file.Size, file.Sha256, imageMember);

    /// <summary>Streams the blob <paramref name="fileId"/> of the caller's tenant (the caller checked permissions) with the safe download
    /// headers; inline (<c>?inline=1</c>) only when <paramref name="allowInline"/> and the stored (sniffed) type is a raster image.</summary>
    internal static async Task SendBlobAsync(KeelCall call, Guid fileId, string fileName, string contentType, long size, byte[] sha256, bool allowInline)
    {
        var blobs = call.Http.RequestServices.GetRequiredService<IBlobStore>();
        await using var content = await blobs.OpenReadAsync(new BlobKey(call.User.TenantId, fileId), call.Aborted)
            ?? throw new KeelNotFoundException();
        var inline = allowInline && call.Http.Request.Query["inline"].ToString() is "1" or "true" && ContentSniffer.IsRasterImage(contentType);
        var response = call.Http.Response;
        var headers = response.Headers;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = inline ? contentType : ContentSniffer.OctetStream;
        response.ContentLength = size;
        headers.ContentDisposition = FileNames.ContentDisposition(fileName, inline);
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers.CacheControl = "private, no-store";
        headers.ETag = "\"" + Convert.ToHexStringLower(sha256)[..32] + "\"";
        await content.CopyToAsync(response.Body, call.Aborted);
    }

    internal static async Task<byte[]> ReadHeaderAsync(IBlobStore blobs, BlobKey key, CancellationToken ct)
    {
        await using var stream = await blobs.OpenReadAsync(key, ct) ?? throw new InvalidOperationException("The stored blob vanished.");
        var header = new byte[ContentSniffer.HeaderBytes];
        var read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        return header[..read];
    }

    /// <summary>The <c>X-File-Name</c> header: percent-encoded UTF-8 (raw text is accepted too); oversized or malformed ⇒ the fallback name.</summary>
    internal static string? DecodeName(string header)
    {
        if (header.Length is 0 or > MaxFileNameHeader) return null;
        try
        {
            return Uri.UnescapeDataString(header);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }
}
