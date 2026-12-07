using System.Net.Http.Headers;
using System.Text;

namespace Keel.Integration.Tests;

/// <summary>
/// Leak tests for file attachments (design §12): a download needs read on the owning object and the member; a file id alone is
/// useless (another user's pending upload, a file attached elsewhere, another tenant's file); every refusal is the same 404 / 400 as a
/// missing file (no existence oracle); names cannot traverse paths; content types are sniffed, never trusted.
/// </summary>
public sealed class FileLeakTests(KeelStack stack)
{
    private const string Photo = nameof(Product.PhotoId), Report = nameof(Inspection.ReportId);
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    private static readonly byte[] Html = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");

    private static Task<HttpResponseMessage> Upload(HttpClient client, string entity, string member, byte[] bytes, string name, string type = "application/octet-stream")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/files?entity={entity}&member={member}") { Content = content };
        request.Headers.Add("X-File-Name", Uri.EscapeDataString(name));
        return client.SendAsync(request);
    }

    private static async Task<Guid> UploadId(HttpClient client, string entity, string member, byte[] bytes, string name, string type = "application/octet-stream") =>
        (await (await Upload(client, entity, member, bytes, name, type)).Json(HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static string Download(Guid product, string member = Photo, bool inline = false) =>
        $"/api/data/{Product.EntityId}/{product}/files/{member}" + (inline ? "?inline=1" : "");

    /// <summary>A 404 problem with its body normalized (traceId removed) for byte-for-byte comparison.</summary>
    private static async Task<string> NotFoundBody(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"Expected 404, got {(int)response.StatusCode}: {text}");
        using var doc = JsonDocument.Parse(text);
        return string.Join("|", doc.RootElement.EnumerateObject().Where(p => p.Name != "traceId").Select(p => p.Name + "=" + p.Value.GetRawText()));
    }

    private static async Task<string> ErrorOf(HttpResponseMessage response, string member)
    {
        var json = await response.Json(HttpStatusCode.BadRequest);
        return json.GetProperty("errors").GetProperty(member)[0].GetString()!;
    }

    private async Task<Guid> ProductWithPhotoAsync(Tenant t, Guid owner, string name)
    {
        var file = await UploadId(t.Manager, Product.EntityId, Photo, Png, name + ".png");
        var json = await (await t.Manager.PostJson(Http.DataUrl(Product.EntityId),
            $$"""{"name":"{{name}}","sku":"{{name}}-sku","price":1,"cost":1,"ownerId":"{{owner}}","photoId":"{{file}}"}""")).Json(HttpStatusCode.Created);
        return json.GetProperty("Id").GetGuid();
    }

    [Fact]
    public async Task Download_NeedsReadOnTheOwner_AndTheMember_AllRefusalsAreIdentical404s()
    {
        var t = new Tenant(stack);
        var rep = Guid.CreateVersion7();
        var other = await ProductWithPhotoAsync(t, t.ManagerId, "Others");
        var own = await ProductWithPhotoAsync(t, rep, "Mine");
        var noPhoto = await t.ProductAsync("NoPhoto", rep);
        var salesRep = t.As(rep, SampleRoles.SalesRep);

        Assert.Equal(HttpStatusCode.OK, (await salesRep.GetAsync(Download(own))).StatusCode);
        var reference = await NotFoundBody(await salesRep.GetAsync(Http.DataUrl(Product.EntityId, other))); // the object GET 404
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync(Download(other))));
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync(Download(other, inline: true))));
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync(Download(Guid.CreateVersion7()))));
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync(Download(noPhoto))));
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync(Download(own, "Nope"))));
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync(Download(own, nameof(Product.Name)))));
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync($"/api/data/{Product.EntityId}/not-a-guid/files/{Photo}")));

        // A role that reads the product but not the member: the same 404, and no $files entry.
        var blind = t.As(Guid.CreateVersion7(), TestRoles.PhotoBlind);
        Assert.Equal(reference, await NotFoundBody(await blind.GetAsync(Download(own))));
        var got = await (await blind.GetAsync(Http.DataUrl(Product.EntityId, own))).Json();
        Assert.False(got.TryGetProperty("$files", out _));
        Assert.False(got.TryGetProperty(Photo, out _));
    }

    [Fact]
    public async Task AFileIdAloneIsUseless_OtherUsersPending_AttachedElsewhere_Random_AllTheSame400()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("Target", t.ManagerId);
        var otherUser = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        var foreignPending = await UploadId(otherUser, Product.EntityId, Photo, Png, "theirs.png");
        var attachedElsewhere = await ProductWithPhotoAsync(t, t.ManagerId, "Holder");
        var attachedId = (await t.GetAsync(Product.EntityId, attachedElsewhere)).GetProperty(Photo).GetGuid();

        // Someone else's pending upload cannot be previewed (identical to a random id).
        var reference = await NotFoundBody(await t.Manager.GetAsync($"/api/files/{Guid.CreateVersion7()}"));
        Assert.Equal(reference, await NotFoundBody(await t.Manager.GetAsync($"/api/files/{foreignPending}")));
        Assert.Equal(reference, await NotFoundBody(await t.Manager.GetAsync($"/api/files/{attachedId}")));
        Assert.Equal(HttpStatusCode.OK, (await otherUser.GetAsync($"/api/files/{foreignPending}")).StatusCode);

        var random = await ErrorOf(await t.Manager.PatchJson(Http.DataUrl(Product.EntityId, product), $$"""{"photoId":"{{Guid.CreateVersion7()}}"}"""), Photo);
        Assert.Equal("The file does not exist.", random);
        Assert.Equal(random, await ErrorOf(await t.Manager.PatchJson(Http.DataUrl(Product.EntityId, product), $$"""{"photoId":"{{foreignPending}}"}"""), Photo));
        Assert.Equal(random, await ErrorOf(await t.Manager.PatchJson(Http.DataUrl(Product.EntityId, product), $$"""{"photoId":"{{attachedId}}"}"""), Photo));
        // A file uploaded for another member (any-file report) does not satisfy the image member either.
        var report = await UploadId(t.Manager, Inspection.EntityId, Report, Html, "r.html");
        Assert.Equal(random, await ErrorOf(await t.Manager.PatchJson(Http.DataUrl(Product.EntityId, product), $$"""{"photoId":"{{report}}"}"""), Photo));
        Assert.Equal("", await stack.AdminScalarAsync($"SELECT owner_id FROM keel.file WHERE id = '{foreignPending}'"));
    }

    [Fact]
    public async Task CrossTenant_FilesAreInvisible_InTheApi_TheDatabase_AndTheBlobPath()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        var fileA = await UploadId(a.Manager, Product.EntityId, Photo, Png, "a.png");
        var productB = await b.ProductAsync("InB", b.ManagerId);
        // Same user id in another tenant: still invisible.
        var sameUserInB = stack.Client(a.ManagerId, b.Id, SampleRoles.Manager);
        await (await sameUserInB.GetAsync($"/api/files/{fileA}")).Problem(HttpStatusCode.NotFound);
        Assert.Equal("The file does not exist.", await ErrorOf(await b.Manager.PatchJson(Http.DataUrl(Product.EntityId, productB), $$"""{"photoId":"{{fileA}}"}"""), Photo));

        await using var connection = new NpgsqlConnection(stack.AppConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await using (var set = new NpgsqlCommand("SELECT set_config('app.tenant_id', $1, true)", connection, tx))
        {
            set.Parameters.Add(new NpgsqlParameter { Value = b.Id.ToString() });
            await set.ExecuteScalarAsync();
        }
        await using (var count = new NpgsqlCommand("SELECT count(*) FROM keel.file WHERE id = $1", connection, tx))
        {
            count.Parameters.Add(new NpgsqlParameter { Value = fileA });
            Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync()));
        }
        Assert.True(File.Exists(Path.Combine(stack.FilesRoot, a.Id.ToString("N"), fileA.ToString("N")[..2], fileA.ToString("N"))));
    }

    [Fact]
    public async Task Names_CannotTraversePaths_AndTypesAreSniffed()
    {
        var t = new Tenant(stack);
        var evil = await (await Upload(t.Manager, Product.EntityId, Photo, Png, "..\\..\\evil‮gnp.exe", "image/png")).Json(HttpStatusCode.Created);
        Assert.Equal("evilgnp.exe", evil.GetProperty("fileName").GetString());
        var slash = await (await Upload(t.Manager, Product.EntityId, Photo, Png, "../../etc/passwd", "image/png")).Json(HttpStatusCode.Created);
        Assert.Equal("passwd", slash.GetProperty("fileName").GetString());
        Assert.False(File.Exists(Path.Combine(stack.FilesRoot, "..", "passwd")));

        // HTML claiming to be a PNG is refused on the image member; on the any-file member it is stored as octet-stream.
        await (await Upload(t.Manager, Product.EntityId, Photo, Html, "x.png", "image/png")).Problem(HttpStatusCode.BadRequest);
        var html = await (await Upload(t.Manager, Inspection.EntityId, Report, Html, "x.html", "text/html")).Json(HttpStatusCode.Created);
        Assert.Equal("application/octet-stream", html.GetProperty("contentType").GetString());
        var preview = await t.Manager.GetAsync($"/api/files/{html.GetProperty("id").GetGuid()}?inline=1");
        Assert.Equal("application/octet-stream", preview.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("attachment;", preview.Content.Headers.GetValues("Content-Disposition").Single());
        Assert.Equal("nosniff", preview.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task Upload_IsRefused_ForReadOnlyRoles_AndInvisibleMembers()
    {
        await (await Upload(stack.Victor, Product.EntityId, Photo, Png, "v.png")).Problem(HttpStatusCode.Forbidden);
        // Telemetry operators cannot see products at all: the member does not exist for them.
        await (await Upload(stack.Tina, Product.EntityId, Photo, Png, "t.png")).Problem(HttpStatusCode.NotFound);
    }
}
