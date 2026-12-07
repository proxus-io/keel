using System.Net.Http.Headers;
using System.Text;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Object sets (<c>/api/object-sets</c>, <c>{"inSet":..}</c>): a shared set always runs with the caller's permissions (a weaker caller gets
/// fewer rows, never an error or the creator's rows), a set the caller cannot evaluate is indistinguishable from an unknown one, traversal
/// never crosses hidden nodes, personal sets stay private, tenants are isolated, sharing needs the tenant-settings capability, nesting and
/// cycles are rejected and stale versions conflict.
/// </summary>
public sealed class ObjectSetLeakTests(KeelStack stack)
{
    private const string P = Product.EntityId;
    private const string C = Category.EntityId;
    private const string Sets = "/api/object-sets";

    private static string Body(string name, string entity, string criteria, string scope = "tenant", string traverse = "[]") =>
        $$"""{"name":"{{name}}","caption":"{{name}} caption","entity":"{{entity}}","scope":"{{scope}}","criteria":{{criteria}},"traverse":{{traverse}}}""";

    private static async Task<(Guid Id, long Version)> CreateAsync(HttpClient client, string body)
    {
        var json = await (await client.PostJson(Sets, body)).Json(HttpStatusCode.Created);
        return (json.GetProperty("id").GetGuid(), json.GetProperty("version").GetInt64());
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, Guid id, string? body, long? version)
    {
        var request = new HttpRequestMessage(method, $"{Sets}/{id}");
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (version is { } v) request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{v}\""));
        return client.SendAsync(request);
    }

    private static async Task<HashSet<Guid>> RowIds(HttpClient client, string name, string body = "{}") =>
        [.. (await (await client.PostJson($"{Sets}/{name}/rows", body)).Json()).GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Id").GetGuid())];

    private static async Task<long> CountOf(HttpClient client, string name) =>
        (await (await client.GetAsync($"{Sets}/{name}/count")).Json()).GetProperty("count").GetInt64();

    private static async Task<List<string>> Names(HttpClient client) =>
        [.. (await (await client.GetAsync(Sets)).Json()).GetProperty("sets").EnumerateArray().Select(s => s.GetProperty("name").GetString()!)];

    [Fact]
    public async Task SharedSet_RunsWithTheCallersPermissions_FewerRowsNoError()
    {
        var t = new Tenant(stack);
        var me = Guid.CreateVersion7();
        var mine = await t.ProductAsync("mine", me, price: 5m);
        var theirs = await t.ProductAsync("theirs", Guid.CreateVersion7(), price: 6m);
        await t.ProductAsync("dear", me, price: 500m);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        await CreateAsync(admin, Body("Cheap", P, """{"field":"Price","op":"lt","value":50}"""));

        Assert.Equal(new[] { mine, theirs }.Order(), (await RowIds(t.Manager, "Cheap")).Order());
        Assert.Equal(2, await CountOf(t.Manager, "Cheap"));
        var own = t.As(me, TestRoles.OwnProducts);
        Assert.Equal([mine], await RowIds(own, "Cheap"));
        Assert.Equal(1, await CountOf(own, "Cheap"));
        Assert.Equal([mine], await own.Ids(P, Filter("""{"inSet":"Cheap"}""")));
        Assert.Equal([mine], await own.Ids(P, Filter("""{"and":[{"inSet":"Cheap"},{"field":"Name","op":"contains","value":"i"}]}""")));
        Assert.Contains("Cheap", await Names(own));

        // Another tenant knows nothing about it, even its administrator.
        var other = new Tenant(stack);
        var otherAdmin = other.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        Assert.DoesNotContain("Cheap", await Names(otherAdmin));
        await (await otherAdmin.GetAsync($"{Sets}/Cheap")).Problem(HttpStatusCode.NotFound);
        await (await otherAdmin.PostJson(QueryUrl(P), Filter("""{"inSet":"Cheap"}"""))).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ASetTheCallerCannotEvaluate_IsIndistinguishableFromAnUnknownSet()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        await t.ProductAsync("p", Guid.CreateVersion7());
        await CreateAsync(admin, Body("Costly", P, """{"field":"Cost","op":"gt","value":1}"""));
        Assert.Single(await RowIds(admin, "Costly"));

        var own = t.As(Guid.CreateVersion7(), TestRoles.OwnProducts); // Cost hidden
        Assert.DoesNotContain("Costly", await Names(own));
        var hidden = await (await own.GetAsync($"{Sets}/Costly")).Problem(HttpStatusCode.NotFound);
        Assert.Equal(await (await own.GetAsync($"{Sets}/Nope")).Problem(HttpStatusCode.NotFound), hidden);
        Assert.Equal(await (await own.PostJson($"{Sets}/Nope/rows", "{}")).Problem(HttpStatusCode.NotFound),
            await (await own.PostJson($"{Sets}/Costly/rows", "{}")).Problem(HttpStatusCode.NotFound));
        var inHidden = await (await own.PostJson(QueryUrl(P), Filter("""{"inSet":"Costly"}"""))).Problem(HttpStatusCode.BadRequest);
        var inUnknown = await (await own.PostJson(QueryUrl(P), Filter("""{"inSet":"Nopely"}"""))).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(inUnknown.Replace("Nopely", "Costly"), inHidden);
        Assert.DoesNotContain("Cost'", inHidden);
    }

    [Fact]
    public async Task Traversal_NeverCrossesHiddenNodes()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var tools = await t.CategoryAsync("Tools", TestRoles.PublicCategoryCode);
        var secret = await t.CategoryAsync("Secret", "SEC");
        var inTools = await t.ProductAsync("inTools", Guid.CreateVersion7(), category: tools);
        var inSecret = await t.ProductAsync("inSecret", Guid.CreateVersion7(), category: secret);
        // Categories → their products.
        await CreateAsync(admin, Body("SecretProducts", C, """{"field":"Name","op":"eq","value":"Secret"}""",
            traverse: """[{"relation":"products"}]"""));
        await CreateAsync(admin, Body("AllCategoryProducts", C, "null", traverse: """[{"relation":"products"}]"""));
        Assert.Equal([inSecret], await RowIds(admin, "SecretProducts"));
        var set = await (await admin.GetAsync($"{Sets}/SecretProducts")).Json();
        Assert.Equal(P, set.GetProperty("targetEntity").GetString());

        // PublicCatalog reads every product but only 'Tools': the hidden category never yields its products.
        var catalog = t.As(Guid.CreateVersion7(), TestRoles.PublicCatalog);
        Assert.Empty(await RowIds(catalog, "SecretProducts"));
        Assert.Equal([inTools], await RowIds(catalog, "AllCategoryProducts"));
        Assert.Equal([inTools], await catalog.Ids(P, Filter("""{"inSet":"AllCategoryProducts"}""")));
        // CategoryBlind cannot read the source: the set is unknown to it.
        var blind = t.As(Guid.CreateVersion7(), TestRoles.CategoryBlind);
        await (await blind.GetAsync($"{Sets}/AllCategoryProducts")).Problem(HttpStatusCode.NotFound);
        // A traversal must lead somewhere real.
        await (await admin.PostJson(Sets, Body("Bad", C, "null", traverse: """[{"relation":"nope"}]"""))).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PersonalSets_ArePrivate_SharingNeedsTheCapability_AndVersionsConflict()
    {
        var t = new Tenant(stack);
        var alice = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        var bob = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        var list = await (await alice.GetAsync(Sets)).Json();
        Assert.False(list.GetProperty("canShare").GetBoolean());
        await (await alice.PostJson(Sets, Body("Shared", P, "null"))).Problem(HttpStatusCode.Forbidden);
        var (id, version) = await CreateAsync(alice, Body("Mine", P, """{"field":"Price","op":"lt","value":50}""", scope: "user"));
        Assert.Contains("Mine", await Names(alice));
        Assert.DoesNotContain("Mine", await Names(bob));
        await (await bob.GetAsync($"{Sets}/Mine")).Problem(HttpStatusCode.NotFound);
        await (await SendAsync(bob, HttpMethod.Delete, id, null, null)).Problem(HttpStatusCode.NotFound);
        await (await alice.PostJson(Sets, Body("Mine", P, "null", scope: "user"))).Problem(HttpStatusCode.Conflict);

        var update = Body("Mine", P, """{"field":"Price","op":"lt","value":40}""", scope: "user");
        var updated = await (await SendAsync(alice, HttpMethod.Put, id, update, version)).Json();
        Assert.Equal(version + 1, updated.GetProperty("version").GetInt64());
        await (await SendAsync(alice, HttpMethod.Put, id, update, version)).Problem(HttpStatusCode.Conflict);
        await (await SendAsync(alice, HttpMethod.Put, id, Body("Mine", P, "null", scope: "tenant"), version + 1)).Problem(HttpStatusCode.BadRequest);
        await (await SendAsync(alice, HttpMethod.Delete, id, null, version)).Problem(HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(alice, HttpMethod.Delete, id, null, version + 1)).StatusCode);
        Assert.DoesNotContain("Mine", await Names(alice));

        // Shared sets: only with the tenant-settings capability; a manager reads but cannot change them.
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        Assert.True((await (await admin.GetAsync(Sets)).Json()).GetProperty("canShare").GetBoolean());
        var (sharedId, sharedVersion) = await CreateAsync(admin, Body("Shared", P, "null"));
        Assert.Contains("Shared", await Names(bob));
        await (await SendAsync(bob, HttpMethod.Delete, sharedId, null, sharedVersion)).Problem(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Nesting_IsLimited_AndCyclesAreRejected()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var cheap = await t.ProductAsync("cheap", Guid.CreateVersion7(), price: 5m);
        await t.ProductAsync("dear", Guid.CreateVersion7(), price: 500m);
        var (baseId, baseVersion) = await CreateAsync(admin, Body("L0", P, """{"field":"Price","op":"lt","value":50}"""));
        for (var i = 1; i < 3; i++) await CreateAsync(admin, Body("L" + i, P, $$"""{"inSet":"L{{i - 1}}"}"""));
        Assert.Equal([cheap], await RowIds(admin, "L2"));
        await (await admin.PostJson(Sets, Body("L3", P, """{"inSet":"L2"}"""))).Problem(HttpStatusCode.BadRequest);
        // L0 → L2 → L1 → L0 would be a cycle.
        await (await SendAsync(admin, HttpMethod.Put, baseId, Body("L0", P, """{"inSet":"L2"}"""), baseVersion)).Problem(HttpStatusCode.BadRequest);
        // inSet only at the top level of a filter.
        await (await admin.PostJson(QueryUrl(C), Filter("""{"relation":"products","op":"any","where":{"inSet":"L0"}}""")))
            .Problem(HttpStatusCode.BadRequest);
        Assert.Equal([cheap], await RowIds(admin, "L0"));
    }

    private static string Filter(string criteria) => $$"""{"filter":{{criteria}}}""";
}
