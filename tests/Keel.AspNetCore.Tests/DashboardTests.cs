using System.Net.Http.Headers;
using System.Text;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// Runtime dashboards over HTTP (<c>/api/dashboards</c>): CRUD with ETag / If-Match, versions and restore, sharing (personal / roles / tenant,
/// editor roles), validation with the AUTHOR's permissions, the read-time trim for a restricted viewer (stubs + hiddenElements, kept on an
/// editor's save), view-as (read-only, shared only), the capability switch and the MCP tool.
/// </summary>
public sealed class DashboardTests(ApiFixture api)
{
    private const string Options = """{"sparkline":true,"custom":{"nested":[1,2,{"x":null}]}}""";

    private static string Doc(string title, string extraElements = "", string extraItems = "", string variables = "") => $$"""
        {"schema":"keel.dashboard/v1","title":{"en":"{{title}}","tr":"{{title}} TR"},"tags":["ops"],"folder":"Plants/Ist","time":{"from":"now-24h","refresh":30},
         {{variables}}
         "elements":{
           "cost":{"type":"stat","title":"Cost","queries":[{"ref":"A","source":"entity","entity":"{{Product.EntityId}}","aggregates":[{"field":"{{Product.Fields.Cost}}","fn":"sum"}]}],
                   "fieldConfig":{"defaults":{"unit":"currency","decimals":2,"thresholds":[{"value":null,"color":"green"},{"value":100,"color":"red.6"}]} },
                   "options":{{Options}} },
           "note":{"type":"markdown","options":{"content":"Hello **team**"} }{{extraElements}} },
         "layout":{"kind":"grid","sections":[{"id":"main","items":[{"element":"cost","x":0,"y":0,"w":6,"h":4},{"element":"note","x":6,"y":0,"w":18,"h":4}{{extraItems}}]}]} }
        """;

    private static string Save(string doc, string? sharing = null, string? message = null) =>
        "{\"doc\":" + doc + (sharing is null ? "" : ",\"sharing\":" + sharing) + (message is null ? "" : ",\"message\":\"" + message + "\"") + "}";

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, string? json = null, long? ifMatch = null,
        string? viewAs = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (ifMatch is { } v) request.Headers.IfMatch.Add(new EntityTagHeaderValue("\"" + v + "\""));
        if (viewAs is not null) request.Headers.Add("X-Keel-View-As", viewAs);
        return await client.SendAsync(request);
    }

    private static string[] Hidden(JsonElement record) => [.. record.GetProperty("hiddenElements").EnumerateArray().Select(e => e.GetString()!)];

    [Fact]
    public async Task Crud_IfMatch_Versions_Restore_Delete()
    {
        var t = new Tenant(api);
        var manager = t.Manager;
        var created = await Send(manager, HttpMethod.Post, "/api/dashboards", Save(Doc("Line 1")));
        var record = await created.Json(HttpStatusCode.Created);
        var id = record.GetProperty("id").GetGuid();
        Assert.Equal($"/api/dashboards/{id:D}", created.Headers.Location?.ToString());
        Assert.Equal("\"1\"", created.Headers.ETag?.ToString());
        Assert.Equal(("runtime", "Line 1", "Plants/Ist", "personal", true, true), (record.GetProperty("kind").GetString(), record.GetProperty("title").GetString(),
            record.GetProperty("folder").GetString(), record.GetProperty("sharing").GetProperty("scope").GetString(), record.GetProperty("canEdit").GetBoolean(),
            record.GetProperty("mine").GetBoolean()));
        Assert.Empty(Hidden(record));
        // Lossless round trip of the custom options (jsonb normalizes the key order only).
        var options = record.GetProperty("doc").GetProperty("elements").GetProperty("cost").GetProperty("options");
        Assert.True(options.GetProperty("sparkline").GetBoolean());
        Assert.Equal("""[1,2,{"x":null}]""", options.GetProperty("custom").GetProperty("nested").GetRawText());

        var list = await (await manager.GetAsync("/api/dashboards")).Json();
        Assert.True(list.GetProperty("canCreate").GetBoolean());
        Assert.False(list.GetProperty("canShare").GetBoolean()); // managers are no organization-settings editors
        Assert.Contains(list.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == id.ToString("D"));

        var updated = await (await Send(manager, HttpMethod.Put, $"/api/dashboards/{id}", Save(Doc("Line 1 v2"), message: "renamed"), ifMatch: 1)).Json();
        Assert.Equal((2, "Line 1 v2"), (updated.GetProperty("version").GetInt32(), updated.GetProperty("title").GetString()));
        await (await Send(manager, HttpMethod.Put, $"/api/dashboards/{id}", Save(Doc("stale")), ifMatch: 1)).Problem(HttpStatusCode.Conflict);

        var versions = (await (await manager.GetAsync($"/api/dashboards/{id}/versions")).Json()).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([2L, 1L], versions.Select(v => v.GetProperty("version").GetInt64()));
        Assert.Equal("renamed", versions[0].GetProperty("message").GetString());
        var v1 = await (await manager.GetAsync($"/api/dashboards/{id}/versions/1")).Json();
        Assert.Equal("Line 1", v1.GetProperty("doc").GetProperty("title").GetProperty("en").GetString());

        var restored = await (await Send(manager, HttpMethod.Post, $"/api/dashboards/{id}/restore/1", ifMatch: 2)).Json();
        Assert.Equal((3, "Line 1"), (restored.GetProperty("version").GetInt32(), restored.GetProperty("title").GetString()));

        var copy = await (await Send(manager, HttpMethod.Post, $"/api/dashboards/{id}/duplicate", """{"title":"Copy"}""")).Json(HttpStatusCode.Created);
        Assert.Equal(("Copy", 1), (copy.GetProperty("title").GetString(), copy.GetProperty("version").GetInt32()));

        await (await Send(manager, HttpMethod.Delete, $"/api/dashboards/{id}", ifMatch: 2)).Problem(HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(manager, HttpMethod.Delete, $"/api/dashboards/{id}", ifMatch: 3)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/dashboards/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/dashboards/{id}/versions")).StatusCode);
    }

    [Fact]
    public async Task Validation_IsStrict_AndUsesTheAuthorsPermissions()
    {
        var t = new Tenant(api);
        var sales = t.As(Guid.CreateVersion7(), SampleRoles.Sales);
        // Sales cannot read Product.Cost: the author's own input is rejected with the path.
        var problem = await (await Send(sales, HttpMethod.Post, "/api/dashboards", Save(Doc("Mine")))).Json(HttpStatusCode.BadRequest);
        Assert.True(problem.GetProperty("errors").TryGetProperty("$.elements.cost.queries[0].aggregates[0].field", out _), problem.ToString());

        var unknown = Save(Doc("X").Replace("\"tags\":[\"ops\"]", "\"tags\":[\"ops\"],\"colour\":1", StringComparison.Ordinal));
        Assert.Contains("$.doc", await (await Send(t.Manager, HttpMethod.Post, "/api/dashboards", unknown)).Problem(HttpStatusCode.BadRequest), StringComparison.Ordinal);

        // Custom widget types are allowed; their queries are validated; variable nodes must name a declared variable.
        var custom = ""","gauge":{"type":"acme.gauge3d","queries":[{"ref":"A","source":"entity","entity":"PRODUCT","filter":{"field":"Name","op":"eq","param":"name"}}]}"""
            .Replace("PRODUCT", Product.EntityId, StringComparison.Ordinal);
        const string items = """,{"element":"gauge","x":0,"y":4,"w":24,"h":6}""";
        var undeclared = await (await Send(t.Manager, HttpMethod.Post, "/api/dashboards", Save(Doc("C", custom, items)))).Json(HttpStatusCode.BadRequest);
        Assert.True(undeclared.GetProperty("errors").TryGetProperty("$.elements.gauge.queries[0].filter", out _), undeclared.ToString());
        var ok = await (await Send(t.Manager, HttpMethod.Post, "/api/dashboards",
            Save(Doc("C", custom, items, "\"variables\":[{\"kind\":\"text\",\"name\":\"name\",\"default\":\"x\"}],")))).Json(HttpStatusCode.Created);
        Assert.Equal("acme.gauge3d", ok.GetProperty("doc").GetProperty("elements").GetProperty("gauge").GetProperty("type").GetString());

        // The grid has 24 columns.
        var wide = Doc("W").Replace("\"x\":6,\"y\":0,\"w\":18", "\"x\":6,\"y\":0,\"w\":19", StringComparison.Ordinal);
        var grid = await (await Send(t.Manager, HttpMethod.Post, "/api/dashboards", Save(wide))).Json(HttpStatusCode.BadRequest);
        Assert.True(grid.GetProperty("errors").TryGetProperty("$.layout.sections[0].items[1]", out _), grid.ToString());
    }

    [Fact]
    public async Task Sharing_Trim_Editors_And_ViewAs()
    {
        var t = new Tenant(api);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var salesId = Guid.CreateVersion7();
        var sales = t.As(salesId, SampleRoles.Sales);
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);

        var personal = (await (await Send(t.Manager, HttpMethod.Post, "/api/dashboards", Save(Doc("Private")))).Json(HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await (await Send(t.Manager, HttpMethod.Post, "/api/dashboards", Save(Doc("Shared"), """{"scope":"tenant"}"""))).Problem(HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.NotFound, (await sales.GetAsync($"/api/dashboards/{personal}")).StatusCode);

        var shared = await (await Send(admin, HttpMethod.Post, "/api/dashboards", Save(Doc("Shared"), """{"scope":"roles","roles":["Sales"],"editors":{"roles":["Sales"]}}""")))
            .Json(HttpStatusCode.Created);
        var id = shared.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/dashboards/{id}")).StatusCode);

        // Sales sees the layout, the cost widget as a stub only.
        var seen = await (await sales.GetAsync($"/api/dashboards/{id}")).Json();
        Assert.Equal(["cost"], Hidden(seen));
        Assert.Equal("""{"type":"stat"}""", seen.GetProperty("doc").GetProperty("elements").GetProperty("cost").GetRawText());
        Assert.True(seen.GetProperty("canEdit").GetBoolean());
        Assert.False(seen.GetProperty("mine").GetBoolean());
        var titles = (await (await sales.GetAsync("/api/dashboards")).Json()).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).ToList();
        Assert.Equal(["Shared"], titles);

        // The editor saves what they saw (the stub): the stored widget is kept; changing the sharing is the owner's.
        var edited = seen.GetProperty("doc").GetRawText().Replace("\"en\":\"Shared\"", "\"en\":\"Shared by sales\"", StringComparison.Ordinal);
        await (await Send(sales, HttpMethod.Put, $"/api/dashboards/{id}", Save(edited, """{"scope":"tenant"}"""), ifMatch: 1)).Problem(HttpStatusCode.Forbidden);
        await (await Send(sales, HttpMethod.Put, $"/api/dashboards/{id}", Save(edited), ifMatch: 1)).Json();
        var full = await (await admin.GetAsync($"/api/dashboards/{id}")).Json();
        Assert.Equal(("Shared by sales", 2), (full.GetProperty("title").GetString(), full.GetProperty("version").GetInt32()));
        Assert.Equal(Product.EntityId, full.GetProperty("doc").GetProperty("elements").GetProperty("cost").GetProperty("queries")[0].GetProperty("entity").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(sales, HttpMethod.Delete, $"/api/dashboards/{id}", ifMatch: 2)).StatusCode);

        // A duplicate leaves out what the copier cannot read.
        var copy = await (await Send(sales, HttpMethod.Post, $"/api/dashboards/{id}/duplicate")).Json(HttpStatusCode.Created);
        Assert.Equal(["note"], copy.GetProperty("doc").GetProperty("elements").EnumerateObject().Select(p => p.Name));

        // View-as Sales: read-only, shared dashboards only.
        var token = (await (await admin.PostJson("/api/security/view-as", """{"roles":["Sales"],"reason":"check"}""")).Json()).GetProperty("token").GetString()!;
        var asSales = await (await Send(admin, HttpMethod.Get, "/api/dashboards", viewAs: token)).Json();
        Assert.Equal([id.ToString("D")], asSales.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()));
        Assert.False(asSales.GetProperty("canCreate").GetBoolean());
        Assert.Equal(["cost"], Hidden(await (await Send(admin, HttpMethod.Get, $"/api/dashboards/{id}", viewAs: token)).Json()));
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(admin, HttpMethod.Post, "/api/dashboards", Save(Doc("No")), viewAs: token)).StatusCode);
    }

    [Fact]
    public async Task RequireCapability_LimitsBuildingToAllowedRoles_AndMcpListsAndGets()
    {
        var t = new Tenant(api);
        await using var host = McpClient.Host(api, settings: new() { ["Keel:Dashboards:RequireCapability"] = "true" });
        HttpClient Client(Guid user, string role)
        {
            var client = host.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Keel.AspNetCore.Auth.KeelDevTokens.Create(api.Auth, user, t.Id, [role]));
            return client;
        }
        var manager = Client(t.ManagerId, SampleRoles.Manager);
        Assert.False((await (await manager.GetAsync("/api/dashboards")).Json()).GetProperty("canCreate").GetBoolean());
        await (await Send(manager, HttpMethod.Post, "/api/dashboards", Save(Doc("No")))).Problem(HttpStatusCode.Forbidden);
        var adminId = Guid.CreateVersion7();
        var admin = Client(adminId, SampleRoles.Administrator);
        var id = (await (await Send(admin, HttpMethod.Post, "/api/dashboards", Save(Doc("Ops"), """{"scope":"tenant"}"""))).Json(HttpStatusCode.Created))
            .GetProperty("id").GetGuid();

        var mcp = McpClient.For(api, host, t.ManagerId, t.Id, SampleRoles.Manager);
        var listed = await mcp.Data("keel_dashboards", """{"op":"list"}""");
        Assert.Contains(listed.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == id.ToString("D"));
        var got = await mcp.Data("keel_dashboards", $$"""{"op":"get","id":"{{id}}"}""");
        Assert.Equal("Ops", got.GetProperty("title").GetString());
        // Writes are not offered to a caller who may not build dashboards.
        Assert.Equal(["list", "get"], McpClient.Enum(await mcp.Tools(), "keel_dashboards", "op"));
        var adminMcp = McpClient.For(api, host, adminId, t.Id, SampleRoles.Administrator);
        var made = await adminMcp.Data("keel_dashboards", "{\"op\":\"create\",\"doc\":" + Doc("Via MCP") + "}");
        Assert.Equal("Via MCP", made.GetProperty("title").GetString());
    }

    [Fact]
    public async Task StartPage_And_ScheduledSnapshot_AcceptRuntimeDashboards()
    {
        var t = new Tenant(api);
        var manager = t.Manager;
        var id = (await (await Send(manager, HttpMethod.Post, "/api/dashboards", Save(Doc("Snapshot")))).Json(HttpStatusCode.Created)).GetProperty("id").GetGuid();

        // ui.startPage: any runtime dashboard id (dash-{uuid N}) besides the code dashboards; other tokens stay invalid.
        var choice = "dash-" + id.ToString("N");
        var settings = await Send(manager, HttpMethod.Put, "/api/settings/user", "{\"values\":{\"ui.startPage\":\"" + choice + "\"}}");
        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(manager, HttpMethod.Put, "/api/settings/user", "{\"values\":{\"ui.startPage\":\"dash-xyz\"}}")).StatusCode);

        // A dashboard schedule over the runtime dashboard: its stat widgets, run as the reader through the batch query.
        await (await manager.PostJson($"/api/data/{Product.EntityId}",
            $$"""{"name":"Snap","sku":"SNP-1","price":20,"cost":12.5,"ownerId":"{{t.ManagerId}}"}""")).Json(HttpStatusCode.Created);
        var body = "{\"kind\":\"report\",\"name\":\"Snapshot\",\"source\":{\"type\":\"dashboard\",\"dashboard\":\"" + id.ToString("D") +
            "\"},\"recurrence\":{\"type\":\"weekdays\",\"time\":\"07:00\",\"timeZone\":\"Europe/Berlin\"},\"recipients\":[]}";
        var schedule = (await (await manager.PostJson("/api/schedules", body)).Json(HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var run = await (await manager.PostAsync($"/api/schedules/{schedule}/run", null)).Json();
        Assert.Equal("ok", run.GetProperty("status").GetString());
        var entry = (await (await manager.GetAsync("/api/notifications")).Json()).GetProperty("items").EnumerateArray().First();
        Assert.Contains("Snapshot", entry.GetProperty("title").GetString());
        Assert.Contains("Cost: ", entry.GetProperty("body").GetString());
        // The inner queries run as the reader (not anonymously) and the value is formatted with the widget's field config (decimals 2).
        Assert.Matches(@"Cost: 12\.50(\s|$)", entry.GetProperty("body").GetString());

        // Another user cannot schedule a personal dashboard that is not theirs.
        var other = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        await (await other.GetAsync("/api/me")).Json();
        Assert.NotEqual(HttpStatusCode.Created, (await other.PostJson("/api/schedules", body)).StatusCode);
    }
}
