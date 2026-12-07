using Keel.AspNetCore;
using Keel.Data.Postgres;
using Keel.Runtime;
using Keel.Security;
using Microsoft.Extensions.DependencyInjection;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// XAF-style controllers end to end: global logic (ModifiedStampLogic, LockedRowsLogic) for every applicable entity in one transaction,
/// interface logic / actions expanded per entity (per-entity ids, group allow / deny), and app actions (deny by default, explicit allow,
/// audit, view-as read-only).
/// </summary>
public sealed class ControllerTests(KeelStack stack)
{
    private const string Recount = "Inventory.App.Recount";
    private const string AppAudit = "Keel.AppAction"; // ActionEndpoints.AppActionAuditEntity

    private static async Task<Guid> CreateAsync(HttpClient client, string entity, string body) =>
        (await (await client.PostJson(DataUrl(entity), body)).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();

    private static async Task<JsonElement> GetAsync(HttpClient client, string entity, Guid id) => await (await client.GetAsync(DataUrl(entity, id))).Json();

    private static Task<HttpResponseMessage> RunAsync(HttpClient client, string action, string body) => client.PostJson("/api/actions/" + action, body);

    private static async Task<string> CodeAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.TryGetProperty("code", out var code) ? code.GetString() ?? "" : "";
    }

    [Fact]
    public async Task GlobalLogic_StampsEveryApplicableEntity_InOneTransaction_AndRollsBackTogether()
    {
        var t = new Tenant(stack);
        var runtime = stack.Factory.Services.GetRequiredService<KeelRuntime>();
        var user = new CurrentUser(t.ManagerId, t.Id, "manager", [SampleRoles.Manager]);
        Guid toolId, forkliftId;
        await using (var session = runtime.OpenSession(user))
        {
            var tool = session.Create<Tool>();
            tool.Name = "Wrench";
            var forklift = session.Create<Forklift>();
            forklift.Code = "FL-1";
            (toolId, forkliftId) = (tool.Id, forklift.Id);
            await session.CommitAsync();
        }
        // Inserts are not "modifications": the stamp runs on updates only (like the sample's InspectionLogic).
        Assert.Equal(JsonValueKind.Null, (await t.GetAsync(Tool.EntityId, toolId)).GetProperty("ModifiedAt").ValueKind);

        DateTimeOffset now;
        await using (var session = runtime.OpenSession(user))
        {
            now = session.Now;
            (await session.GetAsync<Tool>(toolId, forUpdate: true))!.Name = "Big wrench";
            (await session.GetAsync<Forklift>(forkliftId, forUpdate: true))!.Hours = 12;
            await session.CommitAsync();
        }
        foreach (var (entity, id) in new[] { (Tool.EntityId, toolId), (Forklift.EntityId, forkliftId) })
        {
            var row = await t.GetAsync(entity, id);
            Assert.Equal(now, row.GetProperty("ModifiedAt").GetDateTimeOffset());
            Assert.Equal(t.ManagerId, row.GetProperty("ModifiedBy").GetGuid());
        }

        // One failing object fails the whole commit: the other's change and stamp are rolled back with it.
        await using (var session = runtime.OpenSession(user))
        {
            (await session.GetAsync<Tool>(toolId, forUpdate: true))!.Name = "Renamed";
            (await session.GetAsync<Forklift>(forkliftId, forUpdate: true))!.Hours = -5; // [Range(0, 100000)]
            await Assert.ThrowsAsync<KeelValidationException>(async () => await session.CommitAsync());
        }
        var after = await t.GetAsync(Tool.EntityId, toolId);
        Assert.Equal(("Big wrench", now), (after.GetProperty("Name").GetString(), after.GetProperty("ModifiedAt").GetDateTimeOffset()));
    }

    [Fact]
    public async Task GlobalVeto_BlocksDeletesOfLockedRows_AcrossTypes()
    {
        var t = new Tenant(stack);
        var tool = await CreateAsync(t.Manager, Tool.EntityId, """{"name":"Saw","locked":true}""");
        var forklift = await CreateAsync(t.Manager, Forklift.EntityId, """{"code":"FL-2","locked":true}""");
        var free = await CreateAsync(t.Manager, Tool.EntityId, """{"name":"Drill"}""");

        var problem = await (await t.Manager.DeleteAsync(DataUrl(Tool.EntityId, tool))).Json(HttpStatusCode.BadRequest);
        Assert.Contains("This tool is locked and cannot be deleted.", problem.GetRawText());
        Assert.Contains("is locked and cannot be deleted.", (await (await t.Manager.DeleteAsync(DataUrl(Forklift.EntityId, forklift))).Json(HttpStatusCode.BadRequest)).GetRawText());
        Assert.True((await t.Manager.DeleteAsync(DataUrl(Tool.EntityId, free))).IsSuccessStatusCode);
        Assert.Equal([tool], await t.Manager.Ids(Tool.EntityId));
    }

    [Fact]
    public async Task InterfaceLogic_LockedObjectsCanOnlyBeUnlocked()
    {
        var t = new Tenant(stack);
        var tool = await CreateAsync(t.Manager, Tool.EntityId, """{"name":"Saw","locked":true}""");
        var problem = await (await t.Manager.PatchJson(DataUrl(Tool.EntityId, tool), """{"name":"Changed"}""")).Json(HttpStatusCode.BadRequest);
        Assert.Contains("This object is locked: unlock it before changing it.", problem.GetRawText());
        await (await t.Manager.PatchJson(DataUrl(Tool.EntityId, tool), """{"locked":false}""")).Json();
        await (await t.Manager.PatchJson(DataUrl(Tool.EntityId, tool), """{"name":"Changed"}""")).Json();
        Assert.Equal("Changed", (await t.GetAsync(Tool.EntityId, tool)).GetProperty("Name").GetString());
    }

    [Fact]
    public async Task GlobalLogic_TrustsItsOwnWrites_ButNeverWidensThePermissions()
    {
        var t = new Tenant(stack);
        var editorId = Guid.CreateVersion7();
        var editor = t.As(editorId, ControllerTestRoles.ToolEditor);
        var frozen = await CreateAsync(t.Manager, Tool.EntityId, $$"""{"name":"{{ControllerTestRoles.FrozenTool}}"}""");
        var open = await CreateAsync(t.Manager, Tool.EntityId, """{"name":"Open"}""");

        // The ReadOnly stamp members are trusted when global logic sets them ...
        await (await editor.PatchJson(DataUrl(Tool.EntityId, open), """{"name":"Opened"}""")).Json();
        Assert.Equal(editorId, (await t.GetAsync(Tool.EntityId, open)).GetProperty("ModifiedBy").GetGuid());
        // ... but not in a body,
        Assert.False((await editor.PatchJson(DataUrl(Tool.EntityId, open), $$"""{"modifiedBy":"{{Guid.CreateVersion7()}}"}""")).IsSuccessStatusCode);
        Assert.Equal(editorId, (await t.GetAsync(Tool.EntityId, open)).GetProperty("ModifiedBy").GetGuid());
        // and the logic cannot make an object writable that the caller may not write (object write deny ⇒ 404, nothing stamped).
        Assert.Equal(HttpStatusCode.NotFound, (await editor.PatchJson(DataUrl(Tool.EntityId, frozen), """{"locked":true}""")).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await t.GetAsync(Tool.EntityId, frozen)).GetProperty("ModifiedBy").ValueKind);
    }

    [Fact]
    public async Task InterfaceActions_RunPerEntity_AndGroupIdsAllowAndDenyEveryCopy()
    {
        var t = new Tenant(stack);
        var clerk = t.As(Guid.CreateVersion7(), ControllerTestRoles.EquipmentClerk);
        var tool = await CreateAsync(clerk, Tool.EntityId, """{"name":"Saw"}""");
        var forklift = await CreateAsync(clerk, Forklift.EntityId, """{"code":"FL-3"}""");

        var locked = await (await RunAsync(clerk, "Inventory.Tool.Lock", $$"""{"ids":["{{tool}}"]}""")).Json();
        Assert.Equal("1 locked.", locked.GetProperty("message").GetString());
        await (await RunAsync(clerk, "Inventory.Forklift.Lock", $$"""{"ids":["{{forklift}}"]}""")).Json();
        Assert.True((await t.GetAsync(Tool.EntityId, tool)).GetProperty("Locked").GetBoolean());
        Assert.True((await t.GetAsync(Forklift.EntityId, forklift)).GetProperty("Locked").GetBoolean());
        // The ids are per entity: a forklift id with the tool's copy is "not found".
        Assert.Equal(HttpStatusCode.NotFound, (await RunAsync(t.Manager, "Inventory.Tool.Unlock", $$"""{"ids":["{{forklift}}"]}""")).StatusCode);

        // DenyAction("Inventory.*.Unlock") removes every expanded Unlock: meta, $actions and the endpoint.
        Assert.Equal(HttpStatusCode.Forbidden, (await RunAsync(clerk, "Inventory.Tool.Unlock", $$"""{"ids":["{{tool}}"]}""")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await RunAsync(clerk, "Inventory.Forklift.Unlock", $$"""{"ids":["{{forklift}}"]}""")).StatusCode);
        var meta = await (await clerk.GetAsync("/api/meta")).Json();
        var toolMeta = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Tool.EntityId);
        Assert.Equal(["Inventory.Tool.Lock"], toolMeta.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("id").GetString()));
        Assert.Equal(["Inventory.Tool.Unlock"], (await GetAsync(t.Manager, Tool.EntityId, tool)).GetProperty("$actions").EnumerateArray().Select(a => a.GetString()));
        Assert.Empty((await GetAsync(clerk, Tool.EntityId, tool)).GetProperty("$actions").EnumerateArray());

        // AllowAction("Inventory.*.Lock") lists the copy for a reader, but grants no data access: the target must still be writable.
        var reader = t.As(Guid.CreateVersion7(), ControllerTestRoles.EquipmentReader);
        var readerMeta = await (await reader.GetAsync("/api/meta")).Json();
        var readerTool = readerMeta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Tool.EntityId);
        Assert.Equal(["Inventory.Tool.Lock"], readerTool.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("id").GetString()));
        var other = await CreateAsync(t.Manager, Tool.EntityId, """{"name":"Other"}""");
        Assert.Equal(HttpStatusCode.NotFound, (await RunAsync(reader, "Inventory.Tool.Lock", $$"""{"ids":["{{other}}"]}""")).StatusCode);
        Assert.False((await t.GetAsync(Tool.EntityId, other)).GetProperty("Locked").GetBoolean());
    }

    [Fact]
    public async Task AppAction_IsDeniedByDefault_RunsForAllowedRoles_AndIsAudited()
    {
        var t = new Tenant(stack);
        await CreateAsync(t.Manager, Tool.EntityId, """{"name":"Saw","locked":true}""");
        await CreateAsync(t.Manager, Forklift.EntityId, """{"code":"FL-4"}""");

        // Manager: AllowAllByDefault grants data, not app actions.
        Assert.False((await (await t.Manager.GetAsync("/api/meta")).Json()).TryGetProperty("appActions", out _));
        Assert.Equal(HttpStatusCode.Forbidden, (await RunAsync(t.Manager, Recount, "{}")).StatusCode);

        var runner = t.As(Guid.CreateVersion7(), ControllerTestRoles.AppRunner);
        var meta = await (await runner.GetAsync("/api/meta")).Json();
        var app = Assert.Single(meta.GetProperty("appActions").EnumerateArray());
        Assert.Equal((Recount, "none", "popup"), (app.GetProperty("id").GetString(), app.GetProperty("selection").GetString(), app.GetProperty("kind").GetString()));
        Assert.Equal(["IncludeLocked", "Note"], app.GetProperty("parameters").GetProperty("members").EnumerateArray().Select(m => m.GetProperty("name").GetString()));

        var all = await (await RunAsync(runner, Recount, """{"parameters":{"includeLocked":true}}""")).Json();
        Assert.Equal("2 equipment item(s) counted.", all.GetProperty("message").GetString());
        var unlocked = await (await RunAsync(runner, Recount, """{"parameters":{"includeLocked":false}}""")).Json();
        Assert.Equal("1 equipment item(s) counted.", unlocked.GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await RunAsync(runner, Recount, $$"""{"ids":["{{Guid.CreateVersion7()}}"]}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await RunAsync(runner, Recount, """{"parameters":{"nope":1}}""")).StatusCode);

        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        await (await RunAsync(admin, Recount, "{}")).Json();
        Assert.Equal("3", await stack.AdminScalarAsync(
            $"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{t.Id}' AND entity_id = '{AppAudit}' AND changes LIKE '%{Recount}%'"));
    }

    [Fact]
    public async Task AppAction_UnderViewAs_IsReadOnly()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var start = await (await admin.PostJson("/api/security/view-as", $$"""{"roles":["{{ControllerTestRoles.AppRunner}}"],"reason":"support ticket"}""")).Json();
        var view = stack.Factory.CreateClient();
        view.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        view.DefaultRequestHeaders.Add("X-Keel-View-As", start.GetProperty("token").GetString());
        // The viewed role may run it, and it is listed for it, but view-as never writes (nor audits an action).
        Assert.True((await (await view.GetAsync("/api/meta")).Json()).TryGetProperty("appActions", out _));
        Assert.Equal("keel.viewAs.readOnly", await CodeAsync(await RunAsync(view, Recount, "{}"), HttpStatusCode.Forbidden));
        Assert.Equal("0", await stack.AdminScalarAsync(
            $"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{t.Id}' AND entity_id = '{AppAudit}'"));
    }
}
