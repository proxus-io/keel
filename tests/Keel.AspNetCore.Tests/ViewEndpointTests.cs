namespace Keel.AspNetCore.Tests;

/// <summary>Conditional Appearance is UI only; view layers and variants over HTTP.</summary>
public sealed class ViewEndpointTests(ApiFixture api)
{
    private static string Url(string entity, Guid? id = null) => $"/api/data/{entity}" + (id is { } g ? "/" + g : "");

    [Fact]
    public async Task Appearance_IsNotSecurity_PatchOfLockedPriceOnDiscontinuedProductSucceeds()
    {
        var t = new Tenant(api);
        var id = await t.ProductAsync("Old", t.ManagerId, price: 10m);
        await (await t.Manager.PatchJson(Url(Product.EntityId, id), """{"status":"Discontinued"}""")).Json();

        // The DiscontinuedLocked rule disables Price in the detail form; the server does not enforce it.
        var meta = await (await t.Manager.GetAsync("/api/meta")).Json();
        var product = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Product.EntityId);
        var locked = product.GetProperty("appearance").EnumerateArray().Single(r => r.GetProperty("id").GetString()!.EndsWith(".DiscontinuedLocked", StringComparison.Ordinal));
        Assert.False(locked.GetProperty("enabled").GetBoolean());

        var patched = await (await t.Manager.PatchJson(Url(Product.EntityId, id), """{"price":12.5,"stock":3}""")).Json();
        Assert.Equal(12.5m, patched.GetProperty("Price").GetDecimal());
        Assert.Equal(3, patched.GetProperty("Stock").GetInt32());
    }

    private const string List = "/api/views/Inventory.Product.ListView";
    private const string Detail = "/api/views/Inventory.Product.DetailView";

    private static Task<HttpResponseMessage> Put(HttpClient client, string url, string json, long? ifMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        if (ifMatch is { } v) request.Headers.TryAddWithoutValidation("If-Match", $"\"{v}\"");
        return client.SendAsync(request);
    }

    private static IEnumerable<string> LayoutIds(JsonElement meta, string viewProperty = "detailView")
    {
        var product = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Product.EntityId);
        return Nodes(product.GetProperty(viewProperty).GetProperty("layout")).Select(n => n.GetProperty("id").GetString()!);
    }

    private static IEnumerable<JsonElement> Nodes(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("children", out var children))
            foreach (var c in children.EnumerateArray())
                foreach (var d in Nodes(c)) yield return d;
    }

    [Fact]
    public async Task AppLayerFromTheHost_IsApplied()
    {
        var meta = await (await new Tenant(api).Manager.GetAsync("/api/meta")).Json();
        var supplier = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Supplier.EntityId);
        Assert.Equal("Supplier card", supplier.GetProperty("detailView").GetProperty("caption").GetString());
        Assert.Equal("Name", supplier.GetProperty("listView").GetProperty("sort")[0].GetProperty("field").GetString());
    }

    [Fact]
    public async Task Variants_Crud_OwnerOnly_Concurrency_Duplicates()
    {
        var t = new Tenant(api);
        var alice = t.As(Guid.CreateVersion7(), SampleRoles.Sales);
        var bob = t.As(Guid.CreateVersion7(), SampleRoles.Sales);
        const string state = """{"v":1,"filter":{"field":"Status","op":"eq","value":"Active"},"search":"","sort":[{"field":"Name","desc":false}],"groupBy":null,"columns":[{"id":"Name","visible":true,"width":180}],"columnFilters":{"Name":{"op":"contains","value":"x"}}}""";
        var created = await (await alice.PostJson(List + "/variants", $$"""{"name":"My products","isDefault":true,"state":{{state}}}""")).Json(HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(1, created.GetProperty("version").GetInt64());
        await (await alice.PostJson(List + "/variants", $$"""{"name":"My products","state":{{state}}}""")).Problem(HttpStatusCode.Conflict);

        var mine = await (await alice.GetAsync(List + "/variants")).Json();
        var v = Assert.Single(mine.EnumerateArray());
        Assert.Equal(("My products", true), (v.GetProperty("name").GetString(), v.GetProperty("isDefault").GetBoolean()));
        Assert.Equal("Active", v.GetProperty("state").GetProperty("filter").GetProperty("value").GetString());

        // Another user of the same tenant sees nothing and cannot touch it (404 like a missing variant).
        Assert.Empty((await (await bob.GetAsync(List + "/variants")).Json()).EnumerateArray());
        await (await Put(bob, $"{List}/variants/{id}", $$"""{"name":"Hijack","state":{{state}}}""")).Problem(HttpStatusCode.NotFound);
        await (await bob.DeleteAsync($"{List}/variants/{id}")).Problem(HttpStatusCode.NotFound);

        await (await Put(alice, $"{List}/variants/{id}", $$"""{"name":"Renamed","state":{{state}}}""", ifMatch: 7)).Problem(HttpStatusCode.Conflict);
        var updated = await (await Put(alice, $"{List}/variants/{id}", $$"""{"name":"Renamed","isDefault":false,"state":{{state}}}""", ifMatch: 1)).Json();
        Assert.Equal(2, updated.GetProperty("version").GetInt64());

        // A second default clears the first.
        var second = (await (await alice.PostJson(List + "/variants", """{"name":"B","isDefault":true,"state":{"v":1}}""")).Json(HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await (await Put(alice, $"{List}/variants/{id}", $$"""{"name":"Renamed","isDefault":true,"state":{{state}}}""")).Json();
        var all = (await (await alice.GetAsync(List + "/variants")).Json()).EnumerateArray().ToList();
        Assert.Equal([id], all.Where(x => x.GetProperty("isDefault").GetBoolean()).Select(x => x.GetProperty("id").GetGuid()));

        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync($"{List}/variants/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync($"{List}/variants/{second}")).StatusCode);
        await (await alice.DeleteAsync($"{List}/variants/{id}")).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task VariantState_UnreadableField_FailsLikeUnknownField_DetailViewsAndBadBodiesAre400()
    {
        var t = new Tenant(api);
        var alice = t.As(Guid.CreateVersion7(), SampleRoles.Sales);
        var cost = await (await alice.PostJson(List + "/variants", """{"name":"x","state":{"v":1,"sort":[{"field":"Cost"}]}}""")).Problem(HttpStatusCode.BadRequest);
        var nope = await (await alice.PostJson(List + "/variants", """{"name":"x","state":{"v":1,"sort":[{"field":"Nope"}]}}""")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(cost.Replace("Cost", "X", StringComparison.Ordinal), nope.Replace("Nope", "X", StringComparison.Ordinal));
        var filter = await (await alice.PostJson(List + "/variants", """{"name":"x","state":{"v":1,"filter":{"field":"Cost","op":"gt","value":1}}}""")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(cost.Replace("Cost", "X", StringComparison.Ordinal), filter.Replace("Cost", "X", StringComparison.Ordinal));

        await (await alice.PostJson(Detail + "/variants", """{"name":"x","state":{"v":1}}""")).Problem(HttpStatusCode.BadRequest);
        await (await alice.PostJson(List + "/variants", """{"name":"x","state":{"v":2}}""")).Problem(HttpStatusCode.BadRequest);
        await (await alice.PostJson(List + "/variants", """{"name":"x","state":{"v":1},"owner":"me"}""")).Problem(HttpStatusCode.BadRequest);
        await (await alice.PostJson(List + "/variants", """{"name":"","state":{"v":1}}""")).Problem(HttpStatusCode.BadRequest);
        await (await alice.GetAsync("/api/views/Inventory.Nope.ListView/variants")).Problem(HttpStatusCode.NotFound);
        // Telemetry operators cannot read products: the view does not exist for them.
        await (await t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator).GetAsync(List + "/variants")).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TenantLayer_AdminOnly_ChangesMetaAndETag_NeverWidensAccess()
    {
        var t = new Tenant(api);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        const string ops = """{"ops":[{"op":"move","id":"Cost","parent":"group:Identity","after":null},{"op":"setProp","id":"$view","prop":"caption","value":"Product card"}]}""";
        await (await Put(viewer, Detail + "/layers/tenant", ops)).Problem(HttpStatusCode.Forbidden);
        await (await Put(admin, Detail + "/layers/tenant", """{"ops":[{"op":"move","id":"Ghost","parent":"group:Identity"}]}""")).Problem(HttpStatusCode.BadRequest);

        var before = await viewer.GetAsync("/api/meta");
        var etag = before.Headers.ETag!.Tag;
        var saved = await (await Put(admin, Detail + "/layers/tenant", ops)).Json();
        Assert.Equal(1, saved.GetProperty("version").GetInt64());

        var request = new HttpRequestMessage(HttpMethod.Get, "/api/meta");
        request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        var after = await viewer.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode); // the caption changed: new ETag
        Assert.NotEqual(etag, after.Headers.ETag!.Tag);
        var meta = await after.Json();
        Assert.DoesNotContain("Cost", LayoutIds(meta));     // placed by the tenant, still trimmed for Viewer
        var adminIds = LayoutIds(await (await admin.GetAsync("/api/meta")).Json()).ToList();
        Assert.Equal("Cost", adminIds[adminIds.IndexOf("group:Identity") + 1]);

        var again = new HttpRequestMessage(HttpMethod.Get, "/api/meta");
        again.Headers.TryAddWithoutValidation("If-None-Match", after.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.NotModified, (await viewer.SendAsync(again)).StatusCode);

        var layer = await (await admin.GetAsync(Detail + "/layers/tenant")).Json();
        Assert.Equal(("tenant", 2), (layer.GetProperty("layer").GetString(), layer.GetProperty("ops").GetArrayLength()));
        await (await Put(admin, Detail + "/layers/tenant", ops, ifMatch: 9)).Problem(HttpStatusCode.Conflict);

        // Another tenant is unaffected.
        var other = new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.Administrator);
        await (await other.GetAsync(Detail + "/layers/tenant")).Problem(HttpStatusCode.NotFound);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(Detail + "/layers/tenant")).StatusCode);
        Assert.Equal(etag, (await viewer.GetAsync("/api/meta")).Headers.ETag!.Tag);
    }

    [Fact]
    public async Task UserLayer_UnreadableMember_FailsLikeUnknown_RoleLayer_Report()
    {
        var t = new Tenant(api);
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var cost = await (await Put(viewer, Detail + "/layers/user", """{"ops":[{"op":"insertFirst","parent":"$root","node":{"type":"item","id":"Cost"}}]}"""))
            .Json(HttpStatusCode.BadRequest);
        var nope = await (await Put(viewer, Detail + "/layers/user", """{"ops":[{"op":"insertFirst","parent":"$root","node":{"type":"item","id":"Nope"}}]}"""))
            .Json(HttpStatusCode.BadRequest);
        Assert.Equal(cost.GetProperty("errors").GetRawText().Replace("Cost", "X", StringComparison.Ordinal),
            nope.GetProperty("errors").GetRawText().Replace("Nope", "X", StringComparison.Ordinal));
        // Moving a member the caller cannot read: the same "unknown node" as for one that does not exist.
        var move = await (await Put(viewer, Detail + "/layers/user", """{"ops":[{"op":"move","id":"Cost","parent":"group:Identity"}]}""")).Json(HttpStatusCode.BadRequest);
        var moveNope = await (await Put(viewer, Detail + "/layers/user", """{"ops":[{"op":"move","id":"Nope","parent":"group:Identity"}]}""")).Json(HttpStatusCode.BadRequest);
        Assert.Equal(move.GetProperty("errors").GetRawText().Replace("Cost", "X", StringComparison.Ordinal),
            moveNope.GetProperty("errors").GetRawText().Replace("Nope", "X", StringComparison.Ordinal));

        await (await Put(viewer, List + "/layers/user",
            """{"ops":[{"op":"setProp","id":"Price","prop":"width","value":222},{"op":"setProp","id":"Price","prop":"summary","value":"sum"}]}""")).Json();
        var meta = await (await viewer.GetAsync("/api/meta")).Json();
        var product = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Product.EntityId);
        Assert.Equal(222, product.GetProperty("listView").GetProperty("widths").GetProperty("Price").GetInt32());
        Assert.Equal("sum", product.GetProperty("listView").GetProperty("summaries").GetProperty("Price").GetString());
        await (await Put(viewer, List + "/layers/role?role=Viewer", "{\"ops\":[]}")).Problem(HttpStatusCode.Forbidden);

        await (await Put(admin, List + "/layers/role?role=Nope", "{\"ops\":[]}")).Problem(HttpStatusCode.BadRequest);
        await (await Put(admin, List + "/layers/role?role=Viewer", """{"ops":[{"op":"setProp","id":"Stock","prop":"caption","value":"On hand"}]}""")).Json();
        var report = await (await admin.GetAsync("/api/views/report")).Json();
        Assert.DoesNotContain(report.GetProperty("issues").EnumerateArray(), i => i.GetProperty("layer").GetString() != "app");
        await (await viewer.GetAsync("/api/views/report")).Problem(HttpStatusCode.Forbidden);
        var viewerMeta = await (await viewer.GetAsync("/api/meta")).Json();
        Assert.Contains("On hand", viewerMeta.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("On hand", (await (await admin.GetAsync("/api/meta")).Json()).GetRawText(), StringComparison.Ordinal);
    }
}
