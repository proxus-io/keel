using System.Net.Http.Headers;
using Keel.AspNetCore.Files;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Files;
using Keel.Runtime.Files;
using Npgsql;
using static Keel.AspNetCore.Tests.FileTestData;

namespace Keel.AspNetCore.Tests;

/// <summary>File attachments end to end: upload, pending preview, attach on save, <c>$files</c>, download headers, limits, types, cleanup.</summary>
public sealed class FileEndpointTests(ApiFixture api)
{
    private const string Photo = nameof(Product.PhotoId), Report = nameof(Inspection.ReportId);

    private async Task<string> AdminScalar(string sql)
    {
        await using var connection = new NpgsqlConnection(api.AdminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private Task<string> State(Guid file) => AdminScalar($"SELECT state FROM keel.file WHERE id = '{file}'");

    [Fact]
    public async Task Upload_Preview_AttachOnSave_Download_RoundTrip()
    {
        var t = new Tenant(api);
        var upload = await (await t.Manager.Upload(Product.EntityId, Photo, Png, "Ürün foto.png", "image/png")).Json(HttpStatusCode.Created);
        var fileId = upload.GetProperty("id").GetGuid();
        Assert.Equal("Ürün foto.png", upload.GetProperty("fileName").GetString());
        Assert.Equal("image/png", upload.GetProperty("contentType").GetString());
        Assert.Equal(Png.Length, upload.GetProperty("size").GetInt64());
        Assert.Equal(Sha256Hex(Png), upload.GetProperty("sha256").GetString());
        Assert.Equal("0", await State(fileId));
        Assert.True(File.Exists(BlobPath(api.FilesRoot, t.Id, fileId)));

        // Pending preview: the uploader only.
        var preview = await t.Manager.GetAsync($"/api/files/{fileId}?inline=1");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal(Png, await preview.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/png", preview.Content.Headers.ContentType?.MediaType);

        var created = await (await t.Manager.PostJson($"/api/data/{Product.EntityId}",
            $$"""{"name":"Pic","sku":"PIC-1","price":1,"cost":1,"ownerId":"{{t.ManagerId}}","photoId":"{{fileId}}"}""")).Json(HttpStatusCode.Created);
        var productId = created.GetProperty("Id").GetGuid();
        Assert.Equal("1", await State(fileId));
        Assert.Equal(Product.EntityId + "|" + productId + "|PhotoId",
            await AdminScalar($"SELECT owner_entity_id || '|' || owner_id || '|' || owner_member FROM keel.file WHERE id = '{fileId}'"));

        var got = await (await t.Manager.GetAsync($"/api/data/{Product.EntityId}/{productId}")).Json();
        var meta = got.GetProperty("$files").GetProperty(Photo);
        Assert.Equal("Ürün foto.png", meta.GetProperty("fileName").GetString());
        Assert.Equal("image/png", meta.GetProperty("contentType").GetString());
        Assert.Equal(Png.Length, meta.GetProperty("size").GetInt64());

        // Attached: no longer a pending preview.
        await (await t.Manager.GetAsync($"/api/files/{fileId}")).Problem(HttpStatusCode.NotFound);

        var download = await t.Manager.GetAsync(DownloadUrl(Product.EntityId, productId, Photo));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(Png, await download.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment; filename=\"_r_n foto.png\"; filename*=UTF-8''%C3%9Cr%C3%BCn%20foto.png",
            download.Content.Headers.GetValues("Content-Disposition").Single());
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("default-src 'none'; sandbox", download.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("same-origin", download.Headers.GetValues("Cross-Origin-Resource-Policy").Single());
        Assert.True(download.Headers.CacheControl is { Private: true, NoStore: true });
        Assert.Equal("\"" + Sha256Hex(Png)[..32] + "\"", download.Headers.ETag?.ToString());
        Assert.Equal(Png.Length, download.Content.Headers.ContentLength);

        var inline = await t.Manager.GetAsync(DownloadUrl(Product.EntityId, productId, Photo, inline: true));
        Assert.Equal("image/png", inline.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("inline;", inline.Content.Headers.GetValues("Content-Disposition").Single());
    }

    [Fact]
    public async Task Replace_And_Clear_DetachFiles_AndTheSweepRemovesExpiredOnes()
    {
        var t = new Tenant(api);
        var first = await t.Manager.UploadId(Product.EntityId, Photo, Png, "a.png");
        var productId = (await (await t.Manager.PostJson($"/api/data/{Product.EntityId}",
            $$"""{"name":"Swap","sku":"SWP-1","price":1,"cost":1,"ownerId":"{{t.ManagerId}}","photoId":"{{first}}"}""")).Json(HttpStatusCode.Created))
            .GetProperty("Id").GetGuid();
        var second = await t.Manager.UploadId(Product.EntityId, Photo, Png, "b.png");
        await (await t.Manager.PatchJson($"/api/data/{Product.EntityId}/{productId}", $$"""{"photoId":"{{second}}"}""")).Json();
        Assert.Equal("2", await State(first));
        Assert.Equal("1", await State(second));
        var pending = await t.Manager.UploadId(Product.EntityId, Photo, Png, "never-saved.png");

        // Nothing is old enough yet.
        await using var dataSource = new KeelPostgresDataSource(api.AppConnectionString);
        var store = new PgFileStore(dataSource);
        var blobs = new FileSystemBlobStore(api.FilesRoot);
        Assert.Equal(0, await KeelFileCommands.SweepAsync(store, blobs, t.Id, DateTimeOffset.UtcNow, TimeSpan.FromHours(1), TimeSpan.FromHours(1), default));
        // Expired: the detached and the pending file go (rows and blobs), the attached one stays.
        Assert.Equal(2, await KeelFileCommands.SweepAsync(store, blobs, t.Id, DateTimeOffset.UtcNow.AddSeconds(5), TimeSpan.Zero, TimeSpan.Zero, default));
        Assert.Equal("", await State(first));
        Assert.Equal("", await State(pending));
        Assert.False(File.Exists(BlobPath(api.FilesRoot, t.Id, first)));
        Assert.False(File.Exists(BlobPath(api.FilesRoot, t.Id, pending)));
        Assert.Equal("1", await State(second));
        Assert.True(File.Exists(BlobPath(api.FilesRoot, t.Id, second)));

        // Clearing detaches; deleting the owner detaches its files too (the FK never blocks the delete).
        await (await t.Manager.PatchJson($"/api/data/{Product.EntityId}/{productId}", """{"photoId":null}""")).Json();
        Assert.Equal("2", await State(second));
        var third = await t.Manager.UploadId(Product.EntityId, Photo, Png, "c.png");
        await (await t.Manager.PatchJson($"/api/data/{Product.EntityId}/{productId}", $$"""{"photoId":"{{third}}"}""")).Json();
        Assert.Equal(HttpStatusCode.NoContent, (await t.Manager.DeleteAsync($"/api/data/{Product.EntityId}/{productId}")).StatusCode);
        Assert.Equal("2", await State(third));
    }

    [Fact]
    public async Task Limits_Oversized_Chunked_And_Empty()
    {
        var t = new Tenant(api);
        var big = new byte[2_000_001];
        Png.CopyTo(big, 0);
        var problem = await (await t.Manager.Upload(Product.EntityId, Photo, big, "big.png", "image/png")).Problem(HttpStatusCode.RequestEntityTooLarge);
        Assert.Contains("2000000", problem);

        // Chunked (no Content-Length): enforced while streaming; no partial blob remains.
        var request = new HttpRequestMessage(HttpMethod.Post, UploadUrl(Product.EntityId, Photo))
        {
            Content = new StreamContent(new UnknownLengthStream(big)),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        await (await t.Manager.SendAsync(request)).Problem(HttpStatusCode.RequestEntityTooLarge);
        var tenantDir = Path.Combine(api.FilesRoot, t.Id.ToString("N"));
        Assert.True(!Directory.Exists(tenantDir) || Directory.GetFiles(tenantDir, "*", SearchOption.AllDirectories).Length == 0);
        Assert.Equal("0", await AdminScalar($"SELECT count(*) FROM keel.file WHERE tenant_id = '{t.Id}'"));

        await (await t.Manager.Upload(Product.EntityId, Photo, [], "empty.png", "image/png")).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Types_AreSniffed_ImageMembersRejectNonRaster_AndHtmlIsNeverInline()
    {
        var t = new Tenant(api);
        foreach (var (bytes, name, type) in new[] { (Pdf, "doc.pdf", "image/png"), (Svg, "x.svg", "image/svg+xml"), (Html, "x.png", "image/png") })
        {
            var r = await t.Manager.Upload(Product.EntityId, Photo, bytes, name, type);
            await r.Problem(HttpStatusCode.BadRequest);
        }
        // A PNG declared as a PDF is stored as what it is.
        var spoofed = await (await t.Manager.Upload(Product.EntityId, Photo, Png, "photo.pdf", "application/pdf")).Json(HttpStatusCode.Created);
        Assert.Equal("image/png", spoofed.GetProperty("contentType").GetString());

        // HTML on an any-file member: stored as octet-stream, downloaded as an attachment even with inline=1.
        var html = await (await t.Manager.Upload(Inspection.EntityId, Report, Html, "report.html", "text/html")).Json(HttpStatusCode.Created);
        Assert.Equal("application/octet-stream", html.GetProperty("contentType").GetString());
        var inspection = (await (await t.Manager.PostJson($"/api/data/{Inspection.EntityId}",
            $$"""{"title":"Dock","reportId":"{{html.GetProperty("id").GetGuid()}}"}""")).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
        var download = await t.Manager.GetAsync(DownloadUrl(Inspection.EntityId, inspection, Report, inline: true));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("attachment;", download.Content.Headers.GetValues("Content-Disposition").Single());
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task Upload_NeedsMemberWriteOrCreate_AndAFileMember()
    {
        var t = new Tenant(api);
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        await (await viewer.Upload(Product.EntityId, Photo, Png, "x.png")).Problem(HttpStatusCode.Forbidden);
        await (await t.Manager.Upload(Product.EntityId, "Name", Png, "x.png")).Problem(HttpStatusCode.NotFound);
        await (await t.Manager.Upload(Product.EntityId, "Nope", Png, "x.png")).Problem(HttpStatusCode.NotFound);
        await (await t.Manager.Upload("Inventory.Nope", Photo, Png, "x.png")).Problem(HttpStatusCode.NotFound);
        // Sales may create products: the upload is allowed before the owner exists.
        await t.As(Guid.CreateVersion7(), SampleRoles.Sales).UploadId(Product.EntityId, Photo, Png, "x.png");
    }

    [Fact]
    public async Task Meta_DescribesFileMembers()
    {
        var t = new Tenant(api);
        var meta = await (await t.Manager.GetAsync("/api/meta")).Json();
        var product = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Product.EntityId);
        var photo = product.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == Photo);
        Assert.Equal("image", photo.GetProperty("editorAlias").GetString());
        Assert.Equal(2_000_000, photo.GetProperty("file").GetProperty("maxBytes").GetInt64());
        Assert.True(photo.GetProperty("file").GetProperty("image").GetBoolean());
    }

    /// <summary>A readable stream without a length: HttpClient sends it chunked.</summary>
    private sealed class UnknownLengthStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
