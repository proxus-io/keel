using System.Globalization;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// MCP tools against the real host: listing trimmed per role like /api/meta, the same results and audit as REST (the tools run the REST
/// handlers in process), the channel "mcp" in the audit trail, writes off by default, tenant isolation, deactivated users and truncation.
/// </summary>
public sealed class McpToolTests(ApiFixture api)
{
    [Fact]
    public async Task Tools_AreTrimmedPerRole_LikeMeta()
    {
        await using var host = McpClient.Host(api);
        var tenant = Guid.CreateVersion7();
        var viewer = McpClient.For(api, host, Guid.CreateVersion7(), tenant, SampleRoles.Viewer);
        var tools = await viewer.Tools();
        var readable = McpClient.Enum(tools, "keel_query", "entity");
        Assert.Contains(Product.EntityId, readable);
        Assert.DoesNotContain(SensorReading.EntityId, readable); // Viewer: Deny(SensorReading, Read)
        Assert.DoesNotContain("keel_create", McpClient.Names(tools)); // read-only role: nothing creatable
        Assert.DoesNotContain("keel_update", McpClient.Names(tools));
        Assert.DoesNotContain("keel_delete", McpClient.Names(tools));
        Assert.DoesNotContain("keel_trend", McpClient.Names(tools));
        Assert.DoesNotContain("\"Cost\"", (await viewer.Data("keel_describe", $$"""{"entity":"{{Product.EntityId}}"}""")).GetRawText());
        Assert.Equal(404, (await viewer.Error("keel_describe", $$"""{"entity":"{{SensorReading.EntityId}}"}""")).GetProperty("status").GetInt32());
        Assert.Equal(404, (await viewer.Error("keel_query", $$"""{"entity":"{{SensorReading.EntityId}}"}""")).GetProperty("status").GetInt32());

        var salesRep = McpClient.For(api, host, Guid.CreateVersion7(), tenant, SampleRoles.SalesRep);
        var product = await salesRep.Data("keel_describe", $$"""{"entity":"{{Product.EntityId}}"}""");
        // SalesRep may create products, so Cost / SupplierNotes stay visible as create-only members (like /api/meta: canRead false).
        JsonElement Member(string name) => product.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == name);
        Assert.False(Member("Cost").GetProperty("canRead").GetBoolean());
        Assert.False(Member("SupplierNotes").GetProperty("canRead").GetBoolean());
        Assert.False(Member("Cost").TryGetProperty("filterable", out _));
        Assert.False(Member("Name").TryGetProperty("canRead", out _));

        var operatorTools = await McpClient.For(api, host, Guid.CreateVersion7(), tenant, SampleRoles.TelemetryOperator).Tools();
        Assert.Equal([Device.EntityId, SensorReading.EntityId], McpClient.Enum(operatorTools, "keel_query", "entity").Order());
        Assert.Equal([SensorReading.EntityId], McpClient.Enum(operatorTools, "keel_trend", "entity"));
        Assert.DoesNotContain("keel_create", McpClient.Names(operatorTools)); // telemetry is ingested, not created through MCP

        var nobody = McpClient.For(api, host, Guid.CreateVersion7(), tenant, "unknown-role");
        Assert.Equal(["keel_describe", "keel_schedules", "keel_dashboards"], McpClient.Names(await nobody.Tools())); // own schedules need no entity
        Assert.Empty((await nobody.Data("keel_describe", "{}")).GetProperty("entities").EnumerateArray());

        var sales = await McpClient.For(api, host, Guid.CreateVersion7(), tenant, SampleRoles.Sales).Tools();
        Assert.DoesNotContain(Product.EntityId + ".AdjustPrice", McpClient.Enum(sales, "keel_run_action", "action")); // DenyAction
        Assert.Contains(Product.EntityId + ".Activate", McpClient.Enum(sales, "keel_run_action", "action"));
    }

    [Fact]
    public async Task Writes_AreOffByDefault()
    {
        await using var host = McpClient.Host(api, allowWrites: false);
        var manager = McpClient.For(api, host, Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Manager);
        var names = McpClient.Names(await manager.Tools());
        Assert.Equal(["keel_describe", "keel_query", "keel_aggregate", "keel_get", "keel_neighbors", "keel_expand", "keel_path", "keel_object_sets", "keel_object_set", "keel_trend", "keel_timeseries", "keel_calendar", "keel_schedules", "keel_dashboards"], names);
        var create = await manager.Rpc("tools/call", $$"""{"name":"keel_create","arguments":{"entity":"{{Category.EntityId}}","values":{"name":"X","code":"X"} } }""");
        Assert.Equal(-32602, create.GetProperty("error").GetProperty("code").GetInt32());
        var action = await manager.Rpc("tools/call", $$"""{"name":"keel_run_action","arguments":{"action":"{{Product.EntityId}}.Activate","ids":[]} }""");
        Assert.Equal(-32602, action.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Query_And_Aggregate_MatchRest()
    {
        await using var host = McpClient.Host(api);
        var t = new Tenant(api);
        var category = await t.CategoryAsync("Tools");
        foreach (var name in new[] { "Drill", "Saw", "Hammer" }) await t.ProductAsync(name, t.ManagerId, category: category);
        var mcp = McpClient.For(api, host, t.ManagerId, t.Id, SampleRoles.Manager);

        const string query = """{"filter":{"field":"Name","op":"ne","value":"Saw"},"sort":[{"field":"Name"}],"select":["Name","Price","Category.Name"],"take":50}""";
        var rest = await (await t.Manager.PostJson($"/api/data/{Product.EntityId}/query", query)).Json();
        var viaMcp = await mcp.Data("keel_query", $$"""{"entity":"{{Product.EntityId}}",{{query[1..^1]}}}""");
        Assert.Equal(rest.GetRawText(), viaMcp.GetRawText());
        Assert.Equal(2, viaMcp.GetProperty("rows").GetArrayLength());

        const string groups = """{"groupBy":"Status","aggregates":[{"field":"Price","fn":"sum"}]}""";
        var restGroups = await (await t.Manager.PostJson($"/api/data/{Product.EntityId}/query", groups)).Json();
        var mcpGroups = await mcp.Data("keel_aggregate", $$"""{"entity":"{{Product.EntityId}}",{{groups[1..^1]}}}""");
        Assert.Equal(restGroups.GetProperty("groups").GetRawText(), mcpGroups.GetProperty("groups").GetRawText());

        // Relation criteria go through the same compiler path.
        const string related = """{"filter":{"relation":"category","op":"any","where":{"field":"Name","op":"eq","value":"Tools"}},"select":["Name"],"take":50}""";
        var restRelated = await (await t.Manager.PostJson($"/api/data/{Product.EntityId}/query", related)).Json();
        Assert.Equal(restRelated.GetRawText(), (await mcp.Data("keel_query", $$"""{"entity":"{{Product.EntityId}}",{{related[1..^1]}}}""")).GetRawText());
        Assert.Equal(400, (await mcp.Error("keel_query", $$"""{"entity":"{{Product.EntityId}}","filter":{"relation":"nope","op":"any"} }""")).GetProperty("status").GetInt32());

        // Bad criteria: the REST validation message, as a tool error (status 400), no stack trace.
        var bad = await mcp.Error("keel_query", $$"""{"entity":"{{Product.EntityId}}","filter":{"field":"Nope","op":"eq","value":1} }""");
        Assert.Equal(400, bad.GetProperty("status").GetInt32());
        Assert.False(bad.TryGetProperty("type", out _));
        Assert.Equal(400, (await mcp.Error("keel_query", $$"""{"entity":"{{Product.EntityId}}","limit":5}""")).GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Create_Update_Delete_RunThePipeline_AndAuditTheChannel()
    {
        await using var host = McpClient.Host(api);
        var t = new Tenant(api);
        var mcp = McpClient.For(api, host, t.ManagerId, t.Id, SampleRoles.Manager);

        var created = await mcp.Data("keel_create", $$"""{"entity":"{{Product.EntityId}}","values":{"name":"Lathe","sku":"LATHE-1","price":120,"cost":80,"ownerId":"{{t.ManagerId}}"},"reason":"stock intake"}""");
        var id = created.GetProperty("Id").GetGuid();
        var version = created.GetProperty("$version").GetString();
        var url = $"/api/data/{Product.EntityId}/{id}";
        var restGet = await (await t.Manager.GetAsync(url, TestContext.Current.CancellationToken)).Json();
        Assert.Equal(restGet.GetRawText(), (await mcp.Data("keel_get", $$"""{"entity":"{{Product.EntityId}}","id":"{{id}}"}""")).GetRawText());

        // Validation and business rules apply unchanged (400 with per-member errors; unique SKU).
        var invalid = await mcp.Error("keel_create", $$"""{"entity":"{{Product.EntityId}}","values":{"name":"Dup","sku":"LATHE-1","price":1,"cost":1,"ownerId":"{{t.ManagerId}}"} }""");
        Assert.Equal(400, invalid.GetProperty("status").GetInt32());
        Assert.True(invalid.TryGetProperty("errors", out _));

        // Optimistic concurrency: a stale version is 409 "concurrency"; the current one succeeds.
        var stale = await mcp.Error("keel_update", $$"""{"entity":"{{Product.EntityId}}","id":"{{id}}","values":{"price":130},"version":"999"}""");
        Assert.Equal((409, "concurrency"), (stale.GetProperty("status").GetInt32(), stale.GetProperty("code").GetString()));
        var updated = await mcp.Data("keel_update", $$"""{"entity":"{{Product.EntityId}}","id":"{{id}}","values":{"price":130},"version":{{version}}}""");
        Assert.Equal(130m, updated.GetProperty("Price").GetDecimal());

        // REST change for comparison: no channel.
        await (await t.Manager.PatchJson(url, """{"stock":5}""")).Json();
        var history = (await (await t.Manager.GetAsync(url + "/history", TestContext.Current.CancellationToken)).Json()).GetProperty("entries")
            .EnumerateArray().ToList();
        Assert.Equal(3, history.Count); // newest first: REST update, MCP update, MCP create
        Assert.False(history[0].TryGetProperty("channel", out _));
        Assert.Equal(("mcp", "mcp"), (history[1].GetProperty("channel").GetString(), history[2].GetProperty("channel").GetString()));
        Assert.Equal("stock intake", history[2].GetProperty("reason").GetString());

        var current = (await (await t.Manager.GetAsync(url, TestContext.Current.CancellationToken)).Json()).GetProperty("$version").GetString();
        var deleted = await mcp.Data("keel_delete", $$"""{"entity":"{{Product.EntityId}}","id":"{{id}}","version":"{{current}}"}""");
        Assert.True(deleted.GetProperty("deleted").GetBoolean());
        Assert.Equal(404, (await mcp.Error("keel_get", $$"""{"entity":"{{Product.EntityId}}","id":"{{id}}"}""")).GetProperty("status").GetInt32());
        Assert.Equal(400, (await mcp.Error("keel_get", $$"""{"entity":"{{Product.EntityId}}","id":"not-a-guid"}""")).GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task RunAction_GoesThroughTheActionExecutor()
    {
        await using var host = McpClient.Host(api);
        var t = new Tenant(api);
        var id = await t.ProductAsync("Grinder", t.ManagerId);
        var mcp = McpClient.For(api, host, t.ManagerId, t.Id, SampleRoles.Manager);
        var activate = $$"""{"action":"{{Product.EntityId}}.Activate","ids":["{{id}}"]}""";
        var result = await mcp.Data("keel_run_action", activate);
        Assert.Equal(("1 product activated.", 1), (result.GetProperty("message").GetString(), result.GetProperty("affected").GetInt32()));
        var rest = await (await t.Manager.GetAsync($"/api/data/{Product.EntityId}/{id}", TestContext.Current.CancellationToken)).Json();
        Assert.DoesNotContain(Product.EntityId + ".Activate", rest.GetProperty("$actions").EnumerateArray().Select(a => a.GetString()));
        // TargetCriteria (Status = Draft) no longer holds: 400 with the invalid ids, like REST.
        var again = await mcp.Error("keel_run_action", activate);
        Assert.Equal(400, again.GetProperty("status").GetInt32());
        Assert.Contains(id.ToString(), again.GetRawText());
        var history = (await (await t.Manager.GetAsync($"/api/data/{Product.EntityId}/{id}/history", TestContext.Current.CancellationToken)).Json())
            .GetProperty("entries")[0];
        Assert.Equal("mcp", history.GetProperty("channel").GetString());
    }

    [Fact]
    public async Task CrossTenant_NothingLeaks()
    {
        await using var host = McpClient.Host(api);
        var a = new Tenant(api);
        var b = new Tenant(api);
        var secret = await a.ProductAsync("SecretWidget", a.ManagerId);
        await b.ProductAsync("OwnWidget", b.ManagerId);
        var mcp = McpClient.For(api, host, b.ManagerId, b.Id, SampleRoles.Manager);

        var rows = await mcp.Data("keel_query", $$"""{"entity":"{{Product.EntityId}}","select":["Name"],"take":200}""");
        Assert.DoesNotContain("SecretWidget", rows.GetRawText());
        var get = await mcp.Error("keel_get", $$"""{"entity":"{{Product.EntityId}}","id":"{{secret}}"}""");
        var missing = await mcp.Error("keel_get", $$"""{"entity":"{{Product.EntityId}}","id":"{{Guid.CreateVersion7()}}"}""");
        Assert.Equal((404, missing.GetProperty("detail").GetString()), (get.GetProperty("status").GetInt32(), get.GetProperty("detail").GetString()));
        Assert.Equal(404, (await mcp.Error("keel_update", $$"""{"entity":"{{Product.EntityId}}","id":"{{secret}}","values":{"price":1} }""")).GetProperty("status").GetInt32());
        Assert.Equal(404, (await mcp.Error("keel_delete", $$"""{"entity":"{{Product.EntityId}}","id":"{{secret}}"}""")).GetProperty("status").GetInt32());
        Assert.Equal(404, (await mcp.Error("keel_run_action", $$"""{"action":"{{Product.EntityId}}.Activate","ids":["{{secret}}"]}""")).GetProperty("status").GetInt32());
        var stillThere = await (await a.Manager.GetAsync($"/api/data/{Product.EntityId}/{secret}", TestContext.Current.CancellationToken)).Json();
        Assert.Equal(10m, stillThere.GetProperty("Price").GetDecimal());
    }

    [Fact]
    public async Task DeactivatedUser_IsRefused()
    {
        await using var host = McpClient.Host(api);
        var t = new Tenant(api);
        var victim = Guid.CreateVersion7();
        var mcp = McpClient.For(api, host, victim, t.Id, SampleRoles.Viewer);
        await mcp.Result("ping");
        var admin = McpClient.For(api, host, Guid.CreateVersion7(), t.Id, SampleRoles.Administrator).Http;
        var version = (await (await admin.GetAsync($"/api/users/{victim}", TestContext.Current.CancellationToken)).Json()).GetProperty("version").GetInt64();
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/users/{victim}/deactivate")
        {
            Content = new StringContent("""{"reason":"left"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version.ToString(CultureInfo.InvariantCulture)}\"");
        await (await admin.SendAsync(request, TestContext.Current.CancellationToken)).Json();
        var refused = await mcp.Post("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        var problem = await refused.Json(HttpStatusCode.Forbidden);
        Assert.Equal("keel.users.deactivated", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task LargeResults_AreTruncated_WithANote()
    {
        await using var host = McpClient.Host(api, settings: new() { ["Keel:Mcp:MaxResponseBytes"] = "16384" });
        var t = new Tenant(api);
        for (var batch = 0; batch < 8; batch++)
            await Task.WhenAll(Enumerable.Range(0, 10).Select(async i => await (await t.Manager.PostJson($"/api/data/{Product.EntityId}",
                $$"""{"name":"P{{batch}}{{i}}-{{new string('x', 180)}}","sku":"S{{batch}}{{i}}","price":1,"cost":1,"ownerId":"{{t.ManagerId}}"}""")).Json(HttpStatusCode.Created)));
        var mcp = McpClient.For(api, host, t.ManagerId, t.Id, SampleRoles.Manager);
        var (isError, content) = await mcp.Call("keel_query", $$"""{"entity":"{{Product.EntityId}}","select":["Name"],"take":500}""");
        Assert.False(isError);
        var truncated = content.GetProperty("truncated");
        Assert.Equal(80, truncated.GetProperty("of").GetInt32());
        var returned = truncated.GetProperty("returned").GetInt32();
        Assert.InRange(returned, 1, 79);
        Assert.Equal(returned, content.GetProperty("data").GetProperty("rows").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, content.GetProperty("data").GetProperty("next").ValueKind);
    }
}
