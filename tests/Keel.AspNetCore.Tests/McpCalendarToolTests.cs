namespace Keel.AspNetCore.Tests;

/// <summary>
/// <c>keel_calendar</c>: listed for roles that may read an entity with a business zone, answers like
/// <c>POST /api/data/{entity}/{id}/business-time</c> (the site zone when readable, the organization zone otherwise), validates its arguments.
/// </summary>
public sealed class McpCalendarToolTests(ApiFixture api)
{
    [Fact]
    public async Task Calendar_AnswersInTheSiteZone_AndFallsBackWhenTheSiteIsUnreadable()
    {
        await using var host = McpClient.Host(api, allowWrites: false);
        var t = new Tenant(api);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var warehouse = (await (await admin.PostJson($"/api/data/{Warehouse.EntityId}", """{"name":"Berlin","code":"BER","timeZone":"Europe/Berlin"}"""))
            .Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
        var device = (await (await admin.PostJson($"/api/data/{Device.EntityId}", $$"""{"name":"D1","serialNumber":"S1","warehouseId":"{{warehouse}}"}"""))
            .Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();

        var manager = McpClient.For(api, host, t.ManagerId, t.Id, SampleRoles.Manager);
        Assert.Contains(Device.EntityId, McpClient.Enum(await manager.Tools(), "keel_calendar", "entity"));
        const string at = "2026-12-07T05:30:00Z";
        var now = await manager.Data("keel_calendar", $$"""{"entity":"{{Device.EntityId}}","id":"{{device}}","op":"now","at":"{{at}}"}""");
        Assert.Equal("Europe/Berlin", now.GetProperty("timeZone").GetString());
        Assert.Equal("object", now.GetProperty("zoneSource").GetString());
        Assert.Equal("2026-12-07T06:30:00", now.GetProperty("local").GetString());
        var rest = await (await t.Manager.PostJson($"/api/data/{Device.EntityId}/{device}/business-time", $$"""{"op":"now","at":"{{at}}"}""")).Json();
        Assert.Equal(rest.GetRawText(), now.GetRawText());

        // The operator reads devices but not warehouses: the organization zone, nothing about the site.
        var telemetry = McpClient.For(api, host, Guid.CreateVersion7(), t.Id, SampleRoles.TelemetryOperator);
        var hidden = await telemetry.Data("keel_calendar", $$"""{"entity":"{{Device.EntityId}}","id":"{{device}}","op":"now","at":"{{at}}"}""");
        Assert.Equal("tenant", hidden.GetProperty("zoneSource").GetString());

        Assert.Equal(400, (await manager.Error("keel_calendar", $$"""{"entity":"{{Device.EntityId}}","id":"{{device}}","op":"shiftsBetween","from":"{{at}}"}"""))
            .GetProperty("status").GetInt32());
        Assert.Equal(404, (await manager.Error("keel_calendar", $$"""{"entity":"{{Product.EntityId}}","id":"{{device}}","op":"now"}"""))
            .GetProperty("status").GetInt32());
        Assert.Equal(404, (await McpClient.For(api, host, Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Manager)
            .Error("keel_calendar", $$"""{"entity":"{{Device.EntityId}}","id":"{{device}}","op":"now"}""")).GetProperty("status").GetInt32());
        Assert.DoesNotContain("keel_calendar", McpClient.Names(await McpClient.For(api, host, Guid.CreateVersion7(), t.Id, "unknown-role").Tools()));

        // A cleared zone field is stored as null (inherit), so the object falls back to the organization zone.
        var cleared = await (await admin.PatchJson($"/api/data/{Warehouse.EntityId}/{warehouse}", """{"timeZone":"  ","calendar":""}""")).Json();
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("TimeZone").ValueKind);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("Calendar").ValueKind);
        Assert.Equal("tenant", (await manager.Data("keel_calendar", $$"""{"entity":"{{Device.EntityId}}","id":"{{device}}","op":"now"}"""))
            .GetProperty("zoneSource").GetString());
        await (await admin.PatchJson($"/api/data/{Warehouse.EntityId}/{warehouse}", """{"timeZone":"Mars/Olympus"}""")).Problem(HttpStatusCode.BadRequest);
    }
}
