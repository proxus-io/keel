using System.Net.Http.Headers;
using System.Text;

namespace Keel.Integration.Tests;

/// <summary>
/// Leak tests for <c>[Attachments]</c> (Sample Product: 3 files of 1 MiB, PNG / PDF / text): attachments follow the owner object (read
/// lists and downloads, write adds and removes); an unreadable, foreign-tenant or missing owner, a denied role and unknown ids are all the
/// same 404 as the object GET; size, count and type limits hold; types are sniffed from the bytes; changes are audited on the owner and
/// deleting the owner detaches its files.
/// </summary>
public sealed class AttachmentLeakTests(KeelStack stack)
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    private static readonly byte[] Html = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");
    private static readonly byte[] Exe = [(byte)'M', (byte)'Z', 0x90, 0, 3, 0, 0, 0, 4, 0, 0, 0, 0xFF, 0xFF, 0, 0];

    private static string Url(Guid product, Guid? attachment = null) =>
        $"/api/data/{Product.EntityId}/{product}/attachments" + (attachment is { } a ? "/" + a : "");

    private static Task<HttpResponseMessage> Upload(HttpClient client, Guid product, byte[] bytes, string name, string type = "application/octet-stream")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
        var request = new HttpRequestMessage(HttpMethod.Post, Url(product)) { Content = content };
        request.Headers.Add("X-File-Name", Uri.EscapeDataString(name));
        return client.SendAsync(request);
    }

    private static async Task<Guid> UploadId(HttpClient client, Guid product, byte[] bytes, string name, string type = "application/octet-stream") =>
        (await (await Upload(client, product, bytes, name, type)).Json(HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static async Task<string> NotFoundBody(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"Expected 404, got {(int)response.StatusCode}: {text}");
        using var doc = JsonDocument.Parse(text);
        return string.Join("|", doc.RootElement.EnumerateObject().Where(p => p.Name != "traceId").Select(p => p.Name + "=" + p.Value.GetRawText()));
    }

    private static async Task<List<string>> Names(HttpClient client, Guid product) =>
        [.. (await (await client.GetAsync(Url(product))).Json()).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("fileName").GetString()!)];

    [Fact]
    public async Task Owner_Decides_UnreadableForeignMissingAndDenied_AreTheSame404()
    {
        var t = new Tenant(stack);
        var rep = Guid.CreateVersion7();
        var own = await t.ProductAsync("Mine", rep);
        var other = await t.ProductAsync("Others", t.ManagerId);
        var secret = await UploadId(t.Manager, other, Png, "secret.png", "image/png");
        var salesRep = t.As(rep, SampleRoles.SalesRep);

        var mine = await UploadId(salesRep, own, Png, "mine.png", "image/png");
        Assert.Equal(["mine.png"], await Names(salesRep, own));
        Assert.Equal(HttpStatusCode.OK, (await salesRep.GetAsync(Url(own, mine))).StatusCode);

        var reference = await NotFoundBody(await salesRep.GetAsync(Http.DataUrl(Product.EntityId, other)));
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync(Url(other))));
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync(Url(other, secret))));
        Assert.Equal(reference, await NotFoundBody(await Upload(salesRep, other, Png, "x.png", "image/png")));
        Assert.Equal(reference, await NotFoundBody(await salesRep.DeleteAsync(Url(other, secret))));
        // An attachment id of another object is unknown here, as is a random one or a random owner.
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync(Url(own, secret))));
        Assert.Equal(reference, await NotFoundBody(await salesRep.DeleteAsync(Url(own, secret))));
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync(Url(own, Guid.CreateVersion7()))));
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync(Url(Guid.CreateVersion7()))));
        Assert.Equal(reference, await NotFoundBody(await salesRep.GetAsync($"/api/data/{Product.EntityId}/{own}/attachments/not-a-guid")));
        // Entities without [Attachments]: the same 404 (unknown entity ids are the usual "Unknown entity." 404 of every data route).
        Assert.Equal(reference, await NotFoundBody(await t.Manager.GetAsync($"/api/data/{Category.EntityId}/{Guid.CreateVersion7()}/attachments")));
        await (await t.Manager.GetAsync($"/api/data/Nope.Nope/{own}/attachments")).Problem(HttpStatusCode.NotFound);

        // DenyAttachments: the products stay editable, their attachments are a 404 and the meta has no "attachments".
        var blind = t.As(Guid.CreateVersion7(), TestRoles.AttachmentsBlind);
        Assert.Equal(HttpStatusCode.OK, (await blind.GetAsync(Http.DataUrl(Product.EntityId, other))).StatusCode);
        Assert.Equal(reference, await NotFoundBody(await blind.GetAsync(Url(other))));
        Assert.Equal(reference, await NotFoundBody(await blind.GetAsync(Url(other, secret))));
        Assert.Equal(reference, await NotFoundBody(await Upload(blind, other, Png, "x.png", "image/png")));
        var meta = await (await blind.GetAsync("/api/meta")).Json();
        var product = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Product.EntityId);
        Assert.False(product.TryGetProperty("attachments", out _));
        var managerMeta = await (await t.Manager.GetAsync("/api/meta")).Json();
        Assert.True(managerMeta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Product.EntityId)
            .TryGetProperty("attachments", out _));
    }

    [Fact]
    public async Task CrossTenant_AttachmentsAreInvisible_InTheApi_AndTheDatabase()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        var productA = await a.ProductAsync("InA", a.ManagerId);
        var fileA = await UploadId(a.Manager, productA, Png, "a.png", "image/png");
        var reference = await NotFoundBody(await b.Manager.GetAsync(Http.DataUrl(Product.EntityId, productA)));
        // Same user id, other tenant: nothing.
        var sameUserInB = stack.Client(a.ManagerId, b.Id, SampleRoles.Manager);
        Assert.Equal(reference, await NotFoundBody(await sameUserInB.GetAsync(Url(productA))));
        Assert.Equal(reference, await NotFoundBody(await sameUserInB.GetAsync(Url(productA, fileA))));
        Assert.Equal(reference, await NotFoundBody(await sameUserInB.DeleteAsync(Url(productA, fileA))));
        // B's own product cannot reach A's attachment id either.
        var productB = await b.ProductAsync("InB", b.ManagerId);
        Assert.Equal(reference, await NotFoundBody(await b.Manager.GetAsync(Url(productB, fileA))));

        await using var connection = new NpgsqlConnection(stack.AppConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await using (var set = new NpgsqlCommand("SELECT set_config('app.tenant_id', $1, true)", connection, tx))
        {
            set.Parameters.Add(new NpgsqlParameter { Value = b.Id.ToString() });
            await set.ExecuteScalarAsync();
        }
        await using var count = new NpgsqlCommand("SELECT count(*) FROM keel.attachment WHERE id = $1", connection, tx);
        count.Parameters.Add(new NpgsqlParameter { Value = fileA });
        Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task ReadOnlyCallers_ListAndDownload_ButCannotChange()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("Shared", t.ManagerId);
        var file = await UploadId(t.Manager, product, Png, "shared.png", "image/png");
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        var list = await (await viewer.GetAsync(Url(product))).Json();
        Assert.False(list.GetProperty("canChange").GetBoolean());
        Assert.Equal(3, list.GetProperty("maxCount").GetInt32());
        var download = await viewer.GetAsync(Url(product, file));
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal(Png, await download.Content.ReadAsByteArrayAsync());
        Assert.StartsWith("attachment;", download.Content.Headers.GetValues("Content-Disposition").Single());
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
        await (await Upload(viewer, product, Png, "x.png", "image/png")).Problem(HttpStatusCode.Forbidden);
        await (await viewer.DeleteAsync(Url(product, file))).Problem(HttpStatusCode.Forbidden);
        Assert.Equal(["shared.png"], await Names(t.Manager, product));
    }

    [Fact]
    public async Task Limits_SizeCountAndType_AreEnforced_AndTypesAreSniffed()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("Limits", t.ManagerId);

        // Size: 1 MiB per file (413 before anything is stored).
        await (await Upload(t.Manager, product, new byte[1024 * 1024 + 1], "big.txt", "text/plain")).Problem(HttpStatusCode.RequestEntityTooLarge);
        // Type: sniffed from the bytes. HTML claiming PNG and an executable renamed to .png are refused; so is an empty body.
        await (await Upload(t.Manager, product, Html, "x.png", "image/png")).Problem(HttpStatusCode.BadRequest);
        await (await Upload(t.Manager, product, Exe, "setup.png", "image/png")).Problem(HttpStatusCode.BadRequest);
        await (await Upload(t.Manager, product, Html, "page.html", "text/html")).Problem(HttpStatusCode.BadRequest);
        await (await Upload(t.Manager, product, [], "empty.txt", "text/plain")).Problem(HttpStatusCode.BadRequest);
        Assert.Empty(await Names(t.Manager, product));

        // A PNG sent as octet-stream is stored as image/png; text keeps its accepted hint; names cannot traverse paths.
        var png = await (await Upload(t.Manager, product, Png, "../../etc/photo.png")).Json(HttpStatusCode.Created);
        Assert.Equal("image/png", png.GetProperty("contentType").GetString());
        Assert.Equal("photo.png", png.GetProperty("fileName").GetString());
        var text = await (await Upload(t.Manager, product, Encoding.UTF8.GetBytes("hello"), "notes.txt", "text/plain")).Json(HttpStatusCode.Created);
        Assert.Equal("text/plain", text.GetProperty("contentType").GetString());
        await UploadId(t.Manager, product, Png, "third.png", "image/png");

        // Count: 3 per product.
        var problem = await (await Upload(t.Manager, product, Png, "fourth.png", "image/png")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal("At most 3 attachments are allowed.", problem);
        Assert.Equal(3, (await Names(t.Manager, product)).Count);
        (await t.Manager.DeleteAsync(Url(product, text.GetProperty("id").GetGuid()))).EnsureSuccessStatusCode();
        await UploadId(t.Manager, product, Png, "fourth.png", "image/png");
        Assert.Equal(["photo.png", "third.png", "fourth.png"], await Names(t.Manager, product));
    }

    [Fact]
    public async Task Changes_AreAudited_OnTheOwner_AndDeletingTheOwner_DetachesTheFiles()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("Audited", t.ManagerId);
        var file = await UploadId(t.Manager, product, Png, "audit.png", "image/png");
        (await t.Manager.DeleteAsync(Url(product, file))).EnsureSuccessStatusCode();
        await (await t.Manager.GetAsync(Url(product, file))).Problem(HttpStatusCode.NotFound);

        var history = await (await t.Manager.GetAsync(AuditLeakTests.HistoryUrl(Product.EntityId, product))).Json();
        var changes = history.GetProperty("entries").EnumerateArray()
            .SelectMany(e => e.TryGetProperty("changes", out var c) ? c.EnumerateArray() : Enumerable.Empty<JsonElement>())
            .Where(c => c.TryGetProperty("attachment", out _)).ToList();
        Assert.Equal(2, changes.Count);
        Assert.All(changes, c => Assert.Equal("audit.png", c.GetProperty("attachment").GetString()));
        Assert.Contains(changes, c => c.GetProperty("added").GetBoolean());
        Assert.Contains(changes, c => !c.GetProperty("added").GetBoolean());

        var kept = await UploadId(t.Manager, product, Png, "kept.png", "image/png");
        (await t.Manager.DeleteAsync(Http.DataUrl(Product.EntityId, product))).EnsureSuccessStatusCode();
        Assert.Equal("0", await stack.AdminScalarAsync($"SELECT count(*) FROM keel.attachment WHERE id = '{kept}'"));
        Assert.Equal("2", await stack.AdminScalarAsync($"SELECT state FROM keel.file WHERE id = '{kept}'"));
    }
}
