using System.Globalization;
using Keel.AspNetCore;
using Keel.Data.ClickHouse;
using Keel.Runtime.Time;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.Integration.Tests;

/// <summary>
/// Business time zones and work calendars on the real host (PostgreSQL + ClickHouse): relative periods cut per row in each warehouse's
/// zone (three sites), zoneMode / pinned zones, the organization-zone fallback when the site is unreadable (nothing leaks), work calendar
/// CRUD with optimistic concurrency, the business-time endpoint, ingest-time derivation of production date and shift, an idempotent
/// backfill, and per-site production-day buckets.
/// </summary>
public sealed class BusinessTimeTests(KeelStack stack)
{
    private const string Ingest = $"/api/telemetry/{SensorReading.EntityId}";
    private static readonly string[] Zones = ["Europe/Berlin", "America/Chicago", "Pacific/Kiritimati"];

    private const string ThreeShift = """
        {"name":"ThreeShift","caption":"Three shifts","definition":{"productionDayStart":"06:00","shifts":[
          {"name":"Early","start":"06:00","end":"14:00","days":["mon","tue","wed","thu","fri","sat","sun"]},
          {"name":"Late","start":"14:00","end":"22:00","days":["mon","tue","wed","thu","fri","sat","sun"]},
          {"name":"Night","start":"22:00","end":"06:00","days":["mon","tue","wed","thu","fri","sat","sun"]}]}}
        """;

    private static DateOnly LocalToday(string zone, DateTimeOffset now) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, KeelTimeZones.Find(zone)!).DateTime);

    private static async Task<Guid> CreateAsync(HttpClient client, string entity, string json) =>
        (await (await client.PostJson(Http.DataUrl(entity), json)).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();

    /// <summary>A fresh tenant with one warehouse per zone (calendar ThreeShift) and one device per warehouse installed "today" there.</summary>
    private async Task<(Tenant T, HttpClient Admin, Dictionary<string, Guid> Devices, DateTimeOffset Now)> SitesAsync(bool calendar = false)
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        if (calendar) await (await admin.PostJson("/api/calendars", ThreeShift)).Json(HttpStatusCode.Created);
        var now = DateTimeOffset.UtcNow;
        var devices = new Dictionary<string, Guid>();
        foreach (var zone in Zones)
        {
            var cal = calendar ? ""","calendar":"ThreeShift" """ : "";
            var warehouse = await CreateAsync(admin, Warehouse.EntityId, $$"""{"name":"{{zone}}","code":"W{{devices.Count}}","timeZone":"{{zone}}"{{cal}}}""");
            devices[zone] = await CreateAsync(admin, Device.EntityId,
                $$"""{"name":"D {{zone}}","serialNumber":"S{{devices.Count}}","warehouseId":"{{warehouse}}","installedOn":"{{LocalToday(zone, now):yyyy-MM-dd}}"}""");
        }
        return (t, admin, devices, now);
    }

    private const string Today = "\"filter\":{\"field\":\"InstalledOn\",\"op\":\"inPeriod\",\"period\":\"today\"}";

    [Fact]
    public async Task Today_IsCutPerRow_InEachSitesZone_UnlessTheRequestAnchorsIt()
    {
        var (t, _, devices, now) = await SitesAsync();
        Assert.Equal(devices.Values.ToHashSet(), await t.Manager.Ids(Device.EntityId, "{" + Today + "}"));
        var utc = devices.Where(d => LocalToday(d.Key, now) == LocalToday("UTC", now)).Select(d => d.Value).ToHashSet();
        Assert.Equal(utc, await t.Manager.Ids(Device.EntityId, "{" + Today + ""","zoneMode":"utc"}"""));
        var kiritimati = devices.Where(d => LocalToday(d.Key, now) == LocalToday("Pacific/Kiritimati", now)).Select(d => d.Value).ToHashSet();
        Assert.Equal(kiritimati, await t.Manager.Ids(Device.EntityId, "{" + Today + ""","timeZone":"Pacific/Kiritimati"}"""));
        Assert.Contains(devices["Pacific/Kiritimati"], kiritimati);
        await (await t.Manager.PostJson(Http.QueryUrl(Device.EntityId), "{" + Today + ""","zoneMode":"plant"}""")).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AnUnreadableSite_FallsBackToTheOrganizationZone_WithoutRevealingIt()
    {
        var (t, _, devices, now) = await SitesAsync();
        var telemetry = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator); // devices yes, warehouses no
        var utc = devices.Where(d => LocalToday(d.Key, now) == LocalToday("UTC", now)).Select(d => d.Value).ToHashSet();
        Assert.Equal(utc, await telemetry.Ids(Device.EntityId, "{" + Today + "}"));

        var berlin = devices["Europe/Berlin"];
        var hidden = await (await telemetry.GetAsync($"/api/data/{Device.EntityId}/{berlin}/business-time")).Json();
        Assert.Equal("UTC", hidden.GetProperty("timeZone").GetString());
        Assert.Equal("tenant", hidden.GetProperty("zoneSource").GetString());
        var visible = await (await t.Manager.GetAsync($"/api/data/{Device.EntityId}/{berlin}/business-time")).Json();
        Assert.Equal("Europe/Berlin", visible.GetProperty("timeZone").GetString());
        Assert.Equal("object", visible.GetProperty("zoneSource").GetString());
        // The meta of the operator names no path through the warehouse.
        var meta = await (await telemetry.GetAsync("/api/meta")).Json();
        var device = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Device.EntityId);
        Assert.False(device.TryGetProperty("businessZone", out _));
        // Another tenant's object is a 404, like a missing one.
        await (await new Tenant(stack).Manager.GetAsync($"/api/data/{Device.EntityId}/{berlin}/business-time")).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Calendars_AreManagedByAdministrators_WithVersions_AndDriveShifts()
    {
        var (t, admin, devices, _) = await SitesAsync(calendar: true);
        await (await t.Manager.PostJson("/api/calendars", ThreeShift.Replace("ThreeShift", "Other", StringComparison.Ordinal))).Problem(HttpStatusCode.Forbidden);
        await (await admin.PostJson("/api/calendars", ThreeShift)).Problem(HttpStatusCode.Conflict);
        await (await admin.PostJson("/api/calendars", """{"name":"Bad","definition":{"productionDayStart":"25:00"}}""")).Problem(HttpStatusCode.BadRequest);
        var list = await (await t.Manager.GetAsync("/api/calendars")).Json();
        Assert.False(list.GetProperty("canManage").GetBoolean());
        var calendar = Assert.Single(list.GetProperty("items").EnumerateArray());
        var id = calendar.GetProperty("id").GetGuid();
        var version = calendar.GetProperty("version").GetInt64();

        using (var stale = new HttpRequestMessage(HttpMethod.Put, $"/api/calendars/{id}"))
        {
            stale.Content = new StringContent(ThreeShift, System.Text.Encoding.UTF8, "application/json");
            stale.Headers.TryAddWithoutValidation("If-Match", $"\"{version + 5}\"");
            await (await admin.SendAsync(stale)).Problem(HttpStatusCode.Conflict);
        }

        // Chicago: a week of shifts, 21 occurrences of 8 hours (no DST change in the window).
        var from = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var answer = await (await t.Manager.PostJson($"/api/data/{Device.EntityId}/{devices["America/Chicago"]}/business-time",
            $$"""{"op":"shiftsBetween","from":"{{from:O}}","to":"{{from.AddDays(7):O}}"}""")).Json();
        Assert.Equal("ThreeShift", answer.GetProperty("calendar").GetString());
        var shifts = answer.GetProperty("shifts").EnumerateArray().ToList();
        Assert.InRange(shifts.Count, 21, 22);
        Assert.Contains(shifts, s => s.GetProperty("name").GetString() == "Night");
        await (await t.Manager.PostJson($"/api/data/{Device.EntityId}/{devices["America/Chicago"]}/business-time",
            $$"""{"op":"shiftsBetween","from":"{{from:O}}","to":"{{from.AddDays(90):O}}"}""")).Problem(HttpStatusCode.BadRequest);
    }

    private static string Reading(Guid device, double value, DateTimeOffset at) =>
        $$"""{"deviceId":"{{device}}","metric":"m","value":{{value.ToString(CultureInfo.InvariantCulture)}},"quality":1,"timestamp":"{{at.UtcDateTime:O}}"}""";

    private async Task<string> ChAsync(string sql) => await stack.ClickHouseAdmin().QueryScalarAsync(sql);

    [Fact]
    public async Task Ingest_StoresProductionDateAndShift_Backfill_IsIdempotent_AndSitesGroupByTheirOwnDay()
    {
        var (t, _, devices, _) = await SitesAsync(calendar: true);
        var ingest = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        // 2026-12-07 05:30Z: Berlin 06:30 (Early, production day the 7th); Chicago 23:30 on the 6th (Night of the 6th).
        var at = DateTimeOffset.UtcNow.AddDays(-1);
        at = new DateTimeOffset(at.UtcDateTime.Date, TimeSpan.Zero).AddHours(5).AddMinutes(30);
        var rows = new[] { Reading(devices["Europe/Berlin"], 1, at), Reading(devices["America/Chicago"], 2, at) };
        Assert.Equal(2, (await (await ingest.PostJson(Ingest, "[" + string.Join(',', rows) + "]")).Json(HttpStatusCode.Accepted)).GetProperty("rows").GetInt32());

        var table = ClickHouseDdl.TableName(SensorReading.Descriptor);
        string Stored(Guid device) => $"SELECT concat(business_zone, '|', work_calendar, '|', toString(production_date), '|', shift) FROM {table} " +
                                      $"WHERE tenant_id = toUUID('{t.Id}') AND device_id = toUUID('{device}')";
        var day = DateOnly.FromDateTime(at.UtcDateTime);
        Assert.Equal($"Europe/Berlin|ThreeShift|{day:yyyy-MM-dd}|Early", await ChAsync(Stored(devices["Europe/Berlin"])));
        Assert.Equal($"America/Chicago|ThreeShift|{day.AddDays(-1):yyyy-MM-dd}|Night", await ChAsync(Stored(devices["America/Chicago"])));

        // Rows written without derivation (typed writers, seeders) are filled by the backfill, once.
        var kiritimati = devices["Pacific/Kiritimati"];
        await stack.ClickHouseAdmin().ExecuteAsync($"INSERT INTO {table} (tenant_id, device_id, metric, value, quality, timestamp) VALUES " +
                                                   $"(toUUID('{t.Id}'), toUUID('{kiritimati}'), 'm', 3, 1, fromUnixTimestamp64Milli(toInt64({at.ToUnixTimeMilliseconds()}), 'UTC'))");
        Assert.Equal("\\N", await ChAsync($"SELECT production_date FROM {table} WHERE tenant_id = toUUID('{t.Id}') AND device_id = toUUID('{kiritimati}')"));
        var runtime = stack.Factory.Services.GetRequiredService<KeelRuntime>();
        var resolver = runtime.BusinessTime.StampResolver(t.Id, SensorReading.Descriptor);
        var first = await TelemetryBusinessTime.DeriveAsync(stack.ClickHouseAdmin(), SensorReading.Descriptor, t.Id, resolver, new TelemetryDeriveOptions());
        Assert.Equal((1L, 1), (first.Rows, first.Objects));
        // Kiritimati (+14): 05:30Z is 19:30 local on the same date: production day of that date, Late shift.
        Assert.Equal($"Pacific/Kiritimati|ThreeShift|{day:yyyy-MM-dd}|Late", await ChAsync(Stored(kiritimati)));
        var again = await TelemetryBusinessTime.DeriveAsync(stack.ClickHouseAdmin(), SensorReading.Descriptor, t.Id, resolver, new TelemetryDeriveOptions());
        Assert.Equal(0L, again.Rows);
        var rederived = await TelemetryBusinessTime.DeriveAsync(stack.ClickHouseAdmin(), SensorReading.Descriptor, t.Id, resolver,
            new TelemetryDeriveOptions { Rederive = true, From = at.AddHours(-1), To = at.AddHours(1) });
        Assert.Equal(3L, rederived.Rows);

        // Per-site production-day buckets: Berlin's and Kiritimati's reading fall on `day`, Chicago's on the day before.
        var series = await (await t.Manager.PostJson($"{Ingest}/series",
            $$"""{"from":"{{at.AddDays(-1):O}}","to":"{{at.AddDays(1):O}}","bucket":"productionDay","zoneMode":"business","series":[{"field":"Value","fn":"count"}],"splitBy":"DeviceId"}""")).Json();
        Assert.Equal(JsonValueKind.Null, series.GetProperty("timeZone").ValueKind);
        Assert.Equal("business", series.GetProperty("zoneMode").GetString());
        var dates = series.GetProperty("dates").EnumerateArray().Select(d => DateOnly.Parse(d.GetString()!, CultureInfo.InvariantCulture)).ToList();
        DateOnly DayOf(Guid device)
        {
            var s = series.GetProperty("series").EnumerateArray().Single(x => x.GetProperty("key").GetGuid() == device);
            var counts = s.GetProperty("count").EnumerateArray().Select(c => c.GetInt64()).ToList();
            return dates[counts.FindIndex(c => c > 0)];
        }
        Assert.Equal(day, DayOf(devices["Europe/Berlin"]));
        Assert.Equal(day.AddDays(-1), DayOf(devices["America/Chicago"]));
        Assert.Equal(day, DayOf(kiritimati));

        // A caller who cannot read the site path (devices yes, warehouses no) gets nothing per site: 400 as without a business zone.
        var op = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var perSite = $$"""{"from":"{{at.AddDays(-1):O}}","to":"{{at.AddDays(1):O}}","bucket":"productionDay","zoneMode":"business","series":[{"field":"Value","fn":"count"}]}""";
        await (await op.PostJson($"{Ingest}/series", perSite)).Problem(HttpStatusCode.BadRequest);
        await (await op.PostJson($"{Ingest}/series", perSite.Replace("productionDay", "shift", StringComparison.Ordinal))).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.OK, (await t.Manager.PostJson($"{Ingest}/series", perSite)).StatusCode);
    }

    [Fact]
    public async Task BusinessTime_RejectsInstantsOutsideTheSupportedYears()
    {
        var (_, admin, devices, _) = await SitesAsync(calendar: true);
        var url = $"/api/data/{Device.EntityId}/{devices["Europe/Berlin"]}/business-time";
        await (await admin.GetAsync(url + "?at=0001-01-01T00:00:00Z")).Problem(HttpStatusCode.BadRequest);
        await (await admin.GetAsync(url + "?at=9999-12-31T23:59:59Z")).Problem(HttpStatusCode.BadRequest);
        await (await admin.PostJson(url, """{"op":"shiftsBetween","from":"9999-12-30T00:00:00Z","to":"9999-12-31T23:00:00Z"}""")).Problem(HttpStatusCode.BadRequest);
        await (await admin.PostJson(url, """{"op":"productionDate","at":"0001-01-01T00:00:00Z"}""")).Problem(HttpStatusCode.BadRequest);
        await (await admin.PostJson(url, """{"op":"isWorkingDay","date":"9999-12-31"}""")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(url + "?at=2200-12-31T00:00:00Z")).StatusCode);
    }
}
