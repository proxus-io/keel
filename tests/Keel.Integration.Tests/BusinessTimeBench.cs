using System.Diagnostics;
using System.Globalization;
using Keel.AspNetCore;
using Keel.Data.ClickHouse;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.Integration.Tests;

/// <summary>
/// Opt-in measurement (<c>KEEL_BENCH_BUSINESS_TIME=1</c>, bench/RESULTS.md §8): 100,000 devices in three site zones (per-row
/// <c>today</c> / <c>productionDay</c> in PostgreSQL against the anchored form) and 100,000 readings of devices in three zones in ClickHouse
/// (backfill of the derived columns, per-site production-day buckets against plain day buckets). Latency through HTTP, nearest-rank.
/// </summary>
public sealed class BusinessTimeBench(KeelStack stack, ITestOutputHelper output)
{
    private const int Rows = 100_000;
    private const int Runs = 30;
    private static readonly string[] Zones = ["Europe/Berlin", "America/Chicago", "Pacific/Kiritimati"];

    private static async Task<(double P50, double P95)> TimeAsync(Func<Task> call)
    {
        for (var i = 0; i < 5; i++) await call();
        var ms = new List<double>();
        for (var i = 0; i < Runs; i++)
        {
            var sw = Stopwatch.StartNew();
            await call();
            ms.Add(sw.Elapsed.TotalMilliseconds);
        }
        ms.Sort();
        return (ms[(int)Math.Ceiling(0.5 * Runs) - 1], ms[(int)Math.Ceiling(0.95 * Runs) - 1]);
    }

    private void Report(string name, (double P50, double P95) t) =>
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name,-58} p50 {t.P50,7:F1} ms   p95 {t.P95,7:F1} ms"));

    [Fact]
    public async Task Measure()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KEEL_BENCH_BUSINESS_TIME") == "1", "Set KEEL_BENCH_BUSINESS_TIME=1 to measure.");
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        await (await admin.PostJson("/api/calendars", """
            {"name":"ThreeShift","definition":{"productionDayStart":"06:00","shifts":[
              {"name":"Early","start":"06:00","end":"14:00","days":["mon","tue","wed","thu","fri","sat","sun"]},
              {"name":"Late","start":"14:00","end":"22:00","days":["mon","tue","wed","thu","fri","sat","sun"]},
              {"name":"Night","start":"22:00","end":"06:00","days":["mon","tue","wed","thu","fri","sat","sun"]}]}}
            """)).Json(HttpStatusCode.Created);
        var warehouses = new List<Guid>();
        foreach (var zone in Zones)
            warehouses.Add((await (await admin.PostJson(Http.DataUrl(Warehouse.EntityId),
                $$"""{"name":"{{zone}}","code":"B{{warehouses.Count}}","timeZone":"{{zone}}","calendar":"ThreeShift"}""")).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid());
        var w = warehouses;
        var load = Stopwatch.StartNew();
        await stack.AdminScalarAsync($"""
            INSERT INTO telemetry.device (tenant_id, name, serial_number, warehouse_id, installed_on)
            SELECT '{t.Id}', 'Bench ' || i, 'BS' || i,
                   (ARRAY['{w[0]}'::uuid, '{w[1]}'::uuid, '{w[2]}'::uuid])[1 + i % 3], current_date - (i % 30)
            FROM generate_series(1, {Rows}) AS i;
            ANALYZE telemetry.device;
            """);
        output.WriteLine($"PostgreSQL: {Rows:N0} devices over 3 zones loaded in {load.Elapsed.TotalSeconds:F1} s");

        var manager = t.Manager;
        var query = Http.QueryUrl(Device.EntityId);
        async Task Count(string filter, string extra = "") =>
            await (await manager.PostJson(query, $$"""{"filter":{{filter}},"aggregates":[{"field":"Id","fn":"count"}]{{extra}}}""")).Json();
        async Task Page(string filter, string extra = "") =>
            await (await manager.PostJson(query, $$"""{"filter":{{filter}},"select":["Name","InstalledOn"],"sort":[{"field":"Name"}],"take":50{{extra}}}""")).Json();
        const string today = """{"field":"InstalledOn","op":"inPeriod","period":"today"}""";
        const string week = """{"field":"InstalledOn","op":"inPeriod","period":"thisWeek"}""";
        const string productionDay = """{"field":"InstalledOn","op":"inPeriod","period":"productionDay"}""";
        // Twice: with the server's defaults, then with jit = off (the per-row zone lookup is a correlated subquery whose estimated cost
        // is charged to every row, which pushes the plan over jit_above_cost although the prefilter leaves few lookups).
        foreach (var jit in new[] { "on", "off" })
        {
            await stack.AdminScalarAsync($"ALTER SYSTEM SET jit = {jit}");
            await stack.AdminScalarAsync("SELECT pg_reload_conf()");
            output.WriteLine($"-- PostgreSQL jit = {jit}");
            Report("PG count today, per row (3 zones)", await TimeAsync(() => Count(today)));
            Report("PG count today, zoneMode utc (anchored)", await TimeAsync(() => Count(today, ""","zoneMode":"utc" """)));
            Report("PG count thisWeek, per row", await TimeAsync(() => Count(week)));
            Report("PG count thisWeek, anchored", await TimeAsync(() => Count(week, ""","zoneMode":"utc" """)));
            Report("PG count productionDay, per row (zone + calendar)", await TimeAsync(() => Count(productionDay)));
            Report("PG count productionDay, anchored", await TimeAsync(() => Count(productionDay, ""","zoneMode":"utc" """)));
            Report("PG page of 50 today, per row", await TimeAsync(() => Page(today)));
            Report("PG page of 50 today, anchored", await TimeAsync(() => Page(today, ""","zoneMode":"utc" """)));
        }
        await stack.AdminScalarAsync("ALTER SYSTEM RESET jit");
        await stack.AdminScalarAsync("SELECT pg_reload_conf()");

        // ClickHouse: 100k readings of one device per zone over 30 days, written without the derived columns, then backfilled.
        var devices = new List<Guid>();
        foreach (var id in w)
            devices.Add(Guid.Parse(await stack.AdminScalarAsync($"SELECT id FROM telemetry.device WHERE tenant_id = '{t.Id}' AND warehouse_id = '{id}' LIMIT 1")));
        var table = ClickHouseDdl.TableName(SensorReading.Descriptor);
        var ch = stack.ClickHouseAdmin();
        var end = DateTimeOffset.UtcNow;
        await ch.ExecuteAsync($"""
            INSERT INTO {table} (tenant_id, device_id, metric, value, quality, timestamp)
            SELECT toUUID('{t.Id}'), [toUUID('{devices[0]}'), toUUID('{devices[1]}'), toUUID('{devices[2]}')][1 + number % 3], 'm', number % 100, 1,
                   fromUnixTimestamp64Milli(toInt64({end.ToUnixTimeMilliseconds()} - number * 25920), 'UTC')
            FROM numbers({Rows})
            """);
        var runtime = stack.Factory.Services.GetRequiredService<KeelRuntime>();
        var resolver = runtime.BusinessTime.StampResolver(t.Id, SensorReading.Descriptor);
        var derive = Stopwatch.StartNew();
        var result = await TelemetryBusinessTime.DeriveAsync(ch, SensorReading.Descriptor, t.Id, resolver, new TelemetryDeriveOptions());
        output.WriteLine($"ClickHouse backfill: {result.Rows:N0} rows, {result.Objects} objects, {result.Mutations} mutations in {derive.Elapsed.TotalSeconds:F2} s");
        derive.Restart();
        var again = await TelemetryBusinessTime.DeriveAsync(ch, SensorReading.Descriptor, t.Id, resolver, new TelemetryDeriveOptions());
        output.WriteLine($"ClickHouse backfill again (nothing to do): {again.Rows} rows in {derive.Elapsed.TotalSeconds:F2} s");

        var series = $"/api/telemetry/{SensorReading.EntityId}/series";
        string Body(string bucket, string zone) =>
            $$"""{"from":"{{end.AddDays(-30):O}}","to":"{{end:O}}","bucket":"{{bucket}}"{{zone}},"series":[{"field":"Value","fn":"avg"}],"splitBy":"DeviceId"}""";
        Report("CH series 30 days, bucket 1d (viewer zone)", await TimeAsync(async () => await (await manager.PostJson(series, Body("1d", ""))).Json()));
        Report("CH series 30 days, productionDay per site (stored)", await TimeAsync(async () =>
            await (await manager.PostJson(series, Body("productionDay", ""","zoneMode":"business" """))).Json()));
        Report("CH series 30 days, productionDay one clock (Berlin grid)", await TimeAsync(async () =>
            await (await manager.PostJson(series, Body("productionDay", ""","timeZone":"Europe/Berlin" """))).Json()));
        Report("CH series 30 days, shift per site (stored)", await TimeAsync(async () =>
            await (await manager.PostJson(series, Body("shift", ""","zoneMode":"business" """))).Json()));
    }
}
