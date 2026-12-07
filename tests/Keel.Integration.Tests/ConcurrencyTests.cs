using System.Net.Http.Headers;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>Optimistic concurrency with PostgreSQL <c>xmin</c>: <c>$version</c> / ETag, <c>If-Match</c> on PATCH, DELETE, single-object
/// actions and links, 409 with <c>code: "concurrency"</c>, and concurrent edits of the same object.</summary>
public sealed class ConcurrencyTests(KeelStack stack)
{
    private static HttpRequestMessage Request(HttpMethod method, string url, string? version, string? json = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (json is not null) request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        if (version is not null) request.Headers.IfMatch.Add(new EntityTagHeaderValue("\"" + version + "\""));
        return request;
    }

    private static async Task<string> Conflict(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"Expected 409, got {(int)response.StatusCode}: {text}");
        using var doc = JsonDocument.Parse(text);
        Assert.Equal("concurrency", doc.RootElement.GetProperty("code").GetString());
        return doc.RootElement.GetProperty("detail").GetString()!;
    }

    [Fact]
    public async Task Get_ReturnsVersionAndETag_EveryWriteChangesIt()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("p", t.ManagerId);
        var response = await t.Manager.GetAsync(DataUrl(Product.EntityId, id));
        var json = await response.Json();
        var v1 = json.GetProperty("$version").GetString()!;
        Assert.Equal("\"" + v1 + "\"", response.Headers.ETag!.Tag);
        var patched = await (await t.Manager.SendAsync(Request(HttpMethod.Patch, DataUrl(Product.EntityId, id), v1, """{"Name":"p2"}"""))).Json();
        var v2 = patched.GetProperty("$version").GetString()!;
        Assert.NotEqual(v1, v2);
        Assert.Equal(v2, (await t.GetAsync(Product.EntityId, id)).GetProperty("$version").GetString());
    }

    [Fact]
    public async Task ConcurrentEdits_SecondWriterGets409_AndNothingIsOverwritten()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("p", t.ManagerId);
        var version = (await t.GetAsync(Product.EntityId, id)).GetProperty("$version").GetString()!;
        var alice = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        var bob = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        await (await alice.SendAsync(Request(HttpMethod.Patch, DataUrl(Product.EntityId, id), version, """{"Name":"alice"}"""))).Json();
        var detail = await Conflict(await bob.SendAsync(Request(HttpMethod.Patch, DataUrl(Product.EntityId, id), version, """{"Name":"bob"}""")));
        Assert.Equal("This record was changed by another user. Reload it and apply your changes again.", detail);
        Assert.Equal("alice", (await t.GetAsync(Product.EntityId, id)).GetProperty("Name").GetString());
        await Conflict(await bob.SendAsync(Request(HttpMethod.Delete, DataUrl(Product.EntityId, id), version)));
        await Conflict(await bob.SendAsync(Request(HttpMethod.Post, $"/api/actions/{Product.EntityId}.Discontinue", version, $$"""{"ids":["{{id}}"]}""")));
        var tag = (await (await t.Manager.PostJson(DataUrl(Tag.EntityId), """{"name":"x"}""")).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
        await Conflict(await bob.SendAsync(Request(HttpMethod.Post, $"/api/data/{Product.EntityId}/{id}/collections/Tags/link", version, $$"""{"ids":["{{tag}}"]}""")));

        // Without If-Match the last write wins (clients that do not opt in keep the old behavior); with the fresh version it works.
        var fresh = (await t.GetAsync(Product.EntityId, id)).GetProperty("$version").GetString()!;
        await (await bob.SendAsync(Request(HttpMethod.Patch, DataUrl(Product.EntityId, id), fresh, """{"Name":"bob"}"""))).Json();
        await (await alice.PatchJson(DataUrl(Product.EntityId, id), """{"Name":"alice again"}""")).Json();
        // A malformed If-Match is a 400, a wildcard is no condition.
        await (await alice.SendAsync(Request(HttpMethod.Patch, DataUrl(Product.EntityId, id), "abc", """{"Name":"z"}"""))).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ParallelVersionedPatches_ExactlyOneWins()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("p", t.ManagerId, stock: 0);
        var version = (await t.GetAsync(Product.EntityId, id)).GetProperty("$version").GetString()!;
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            t.Manager.SendAsync(Request(HttpMethod.Patch, DataUrl(Product.EntityId, id), version, $$"""{"Name":"writer {{i}}"}"""))));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }
}
