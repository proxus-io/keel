using System.Net.Http.Headers;
using System.Text;
using Keel.AspNetCore;
using Keel.AspNetCore.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.Integration.Tests;

/// <summary>
/// Time zones and formatting locales on the real host: the per-request precedence reported in <c>/api/meta</c> (user setting, zone claim,
/// organization, lock; formatting locale from settings, header, Accept-Language), settings validation (IANA, Windows ids converted),
/// <c>inPeriod</c> / <c>@today</c> cut in the viewer's zone (or a request's <c>timeZone</c>), UTC PostgreSQL sessions, and ClickHouse
/// 6-hour buckets aligned to the local wall clock across a DST change.
/// </summary>
public sealed class TimeZoneLeakTests(KeelStack stack)
{
    private static Task<HttpResponseMessage> Put(HttpClient client, string url, string json) =>
        client.PutAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    private HttpClient WithClaims(Tenant t, Guid user, string role, Dictionary<string, string> claims)
    {
        var client = stack.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            KeelDevTokens.Create(stack.Auth, user, t.Id, [role], extraClaims: claims));
        return client;
    }

    private static async Task<(string Zone, string ZoneSource, string Locale, string LocaleSource, string Week)> Meta(HttpClient client,
        string? header = null, string? accept = null, string? device = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/meta");
        if (device is not null) request.Headers.Add("X-Keel-Time-Zone", device);
        if (header is not null) request.Headers.Add("X-Keel-Format-Locale", header);
        if (accept is not null) request.Headers.Add("Accept-Language", accept);
        var meta = await (await client.SendAsync(request)).Json();
        return (meta.GetProperty("timeZone").GetString()!, meta.GetProperty("timeZoneSource").GetString()!,
            meta.GetProperty("formatLocale").GetString()!, meta.GetProperty("formatLocaleSource").GetString()!,
            meta.GetProperty("weekStart").GetString()!);
    }

    [Fact]
    public async Task Meta_ReportsThePrecedence_UserOverClaimOverOrganization_AndTheLockWins()
    {
        var t = new Tenant(stack);
        var user = Guid.CreateVersion7();
        var tokyo = WithClaims(t, user, SampleRoles.Manager, new() { ["zoneinfo"] = "Asia/Tokyo" });
        var plain = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);

        Assert.Equal(("UTC", "install"), Pick(await Meta(plain)));
        Assert.Equal(("Asia/Tokyo", "claim"), Pick(await Meta(tokyo)));

        await (await Put(admin, "/api/settings/tenant", """{"values":{"time.zone":"America/Chicago"}}""")).Json();
        Assert.Equal(("America/Chicago", "tenant"), Pick(await Meta(plain)));
        Assert.Equal(("Asia/Tokyo", "claim"), Pick(await Meta(tokyo)));

        // A Windows id is stored as its IANA zone.
        await (await Put(tokyo, "/api/settings/user", """{"values":{"time.zone":"W. Europe Standard Time"}}""")).Json();
        Assert.Equal(("Europe/Berlin", "user"), Pick(await Meta(tokyo)));

        // The organization locks its zone: the user's own value and the claim give way.
        await (await Put(admin, "/api/settings/tenant", """{"values":{"time.zone":"America/Chicago"},"locked":["time.zone"]}""")).Json();
        Assert.Equal(("America/Chicago", "tenant"), Pick(await Meta(tokyo)));

        // Other tenants never see it.
        Assert.Equal(("UTC", "install"), Pick(await Meta(new Tenant(stack).Manager)));
        static (string, string) Pick((string Zone, string Source, string, string, string) m) => (m.Zone, m.Source);
    }

    [Fact]
    public async Task DeviceZone_ComesAfterTheClaim_InvalidIsIgnored_TheLockWins()
    {
        var t = new Tenant(stack);
        var plain = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        var tokyo = WithClaims(t, Guid.CreateVersion7(), SampleRoles.Manager, new() { ["zoneinfo"] = "Asia/Tokyo" });
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        static (string, string) Pick((string Zone, string Source, string, string, string) m) => (m.Zone, m.Source);

        Assert.Equal(("America/Chicago", "device"), Pick(await Meta(plain, device: "America/Chicago")));
        Assert.Equal(("UTC", "install"), Pick(await Meta(plain, device: "Mars/Olympus")));     // ignored, never a 400
        Assert.Equal(("UTC", "install"), Pick(await Meta(plain, device: "../../etc/localtime")));
        Assert.Equal(("Asia/Tokyo", "claim"), Pick(await Meta(tokyo, device: "America/Chicago")));

        await (await Put(admin, "/api/settings/tenant", """{"values":{"time.zone":"Europe/Istanbul"}}""")).Json();
        Assert.Equal(("America/Chicago", "device"), Pick(await Meta(plain, device: "America/Chicago")));
        Assert.Equal(("Europe/Istanbul", "tenant"), Pick(await Meta(plain)));
        await (await Put(plain, "/api/settings/user", """{"values":{"time.zone":"Europe/Berlin"}}""")).Json();
        Assert.Equal(("Europe/Berlin", "user"), Pick(await Meta(plain, device: "America/Chicago")));
        await (await Put(admin, "/api/settings/tenant", """{"values":{"time.zone":"Europe/Istanbul"},"locked":["time.zone"]}""")).Json();
        Assert.Equal(("Europe/Istanbul", "tenant"), Pick(await Meta(plain, device: "America/Chicago")));

        // inPeriod follows the device zone too: "today" in Chicago.
        var chicagoToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago")).DateTime);
        var other = new Tenant(stack);
        var id = await other.ProductAsync("p" + Guid.NewGuid().ToString("N")[..8], other.ManagerId);
        await (await other.Manager.PatchJson(Http.DataUrl(Product.EntityId, id), $$"""{"releasedOn":"{{chicagoToday:yyyy-MM-dd}}"}""")).Json();
        using var query = new HttpRequestMessage(HttpMethod.Post, Http.QueryUrl(Product.EntityId))
        {
            Content = new StringContent("""{"filter":{"field":"ReleasedOn","op":"inPeriod","period":"today"}}""", Encoding.UTF8, "application/json"),
        };
        query.Headers.Add("X-Keel-Time-Zone", "America/Chicago");
        var rows = (await (await other.Manager.SendAsync(query)).Json()).GetProperty("rows");
        Assert.Contains(rows.EnumerateArray(), r => r.GetProperty("Id").GetGuid() == id);
    }

    [Fact]
    public async Task LastDeviceZone_IsStoredOncePerChange_AtMostEveryFiveMinutes_AndAnchorsWorkOnTheUsersBehalf()
    {
        var t = new Tenant(stack);
        var user = Guid.CreateVersion7();
        var client = t.As(user, SampleRoles.Manager);
        string Stored() => $"SELECT coalesce(max(time_zone), '') || '|' || count(*) FROM keel.user_device WHERE tenant_id = '{t.Id}' AND user_id = '{user}'";
        string Stamp() => $"SELECT coalesce(max(updated_at)::text, '') FROM keel.user_device WHERE tenant_id = '{t.Id}' AND user_id = '{user}'";

        await Meta(client);
        Assert.Equal("|0", await stack.AdminScalarAsync(Stored()));
        await Meta(client, device: "America/Chicago");
        Assert.Equal("America/Chicago|1", await stack.AdminScalarAsync(Stored()));
        var stamp = await stack.AdminScalarAsync(Stamp());
        await Meta(client, device: "America/Chicago");
        await (await client.PostJson(Http.QueryUrl(Product.EntityId), "{}")).Json();
        Assert.Equal(stamp, await stack.AdminScalarAsync(Stamp())); // unchanged zone: no write
        await Meta(client, device: "Mars/Olympus");                 // invalid: not stored
        Assert.Equal("America/Chicago|1", await stack.AdminScalarAsync(Stored()));
        // A browser alternating zones costs at most one write per user every 5 minutes (the first change is stored, the next ones wait).
        for (var i = 0; i < 4; i++) await Meta(client, device: i % 2 == 0 ? "Asia/Tokyo" : "America/Chicago");
        Assert.Equal("America/Chicago|1", await stack.AdminScalarAsync(Stored()));
        Assert.Equal(stamp, await stack.AdminScalarAsync(Stamp()));
        // Another user of the tenant and other tenants see nothing (owner and tenant policies).
        Assert.Equal("0", await stack.AdminScalarAsync($"SELECT count(*) FROM keel.user_device WHERE tenant_id = '{t.Id}' AND user_id <> '{user}'"));

        // Work on the user's behalf without a browser: the last device zone, unless the user set a zone.
        var runtime = stack.Factory.Services.GetRequiredService<KeelRuntime>();
        Assert.Equal("America/Chicago", (await runtime.UserAnchorAsync(t.Id, user)).ZoneId);
        await using (var session = await runtime.OpenSessionAsync(new Keel.Security.CurrentUser(user, t.Id, "u", [SampleRoles.Manager])))
            Assert.Equal("America/Chicago", session.Context.Time.ZoneId);
        Assert.Equal("UTC", (await runtime.UserAnchorAsync(t.Id, Guid.CreateVersion7())).ZoneId); // a user never seen: organization
        Assert.Equal("UTC", (await runtime.TenantAnchorAsync(t.Id)).ZoneId);                       // system sessions: unchanged
        await (await Put(client, "/api/settings/user", """{"values":{"time.zone":"Europe/Berlin"}}""")).Json();
        Assert.Equal("Europe/Berlin", (await runtime.UserAnchorAsync(t.Id, user)).ZoneId);
    }

    [Fact]
    public async Task Meta_FormatLocale_SettingOverHeaderOverAcceptLanguage_AndTheWeekStartFollows()
    {
        var t = new Tenant(stack);
        var client = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        var (_, _, locale, source, week) = await Meta(client, accept: "en-US,en;q=0.8");
        Assert.Equal(("en-US", "accept", "sun"), (locale, source, week));
        (_, _, locale, source, week) = await Meta(client, header: "de-DE", accept: "en-US");
        Assert.Equal(("de-DE", "header", "mon"), (locale, source, week));

        await (await Put(client, "/api/settings/user", """{"values":{"ui.formatLocale":"ar-EG"}}""")).Json();
        (_, _, locale, source, week) = await Meta(client, header: "de-DE");
        Assert.Equal(("ar-EG", "user", "sat"), (locale, source, week));
        await (await Put(client, "/api/settings/user", """{"values":{"ui.weekStart":"sun"}}""")).Json();
        Assert.Equal("sun", (await Meta(client, header: "de-DE")).Week);
    }

    [Fact]
    public async Task Settings_RejectUnknownZonesAndMalformedLocales()
    {
        var client = new Tenant(stack).As(Guid.CreateVersion7(), SampleRoles.Manager);
        foreach (var body in new[]
                 {
                     """{"values":{"time.zone":"Mars/Olympus"}}""", """{"values":{"time.zone":"../etc/passwd"}}""",
                     """{"values":{"ui.formatLocale":"not a locale"}}""", """{"values":{"ui.weekStart":"fri"}}""",
                 })
            await (await Put(client, "/api/settings/user", body)).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task InPeriod_AndToday_AreCutInTheViewerZone_OrTheRequestZone()
    {
        var t = new Tenant(stack);
        var tokyo = WithClaims(t, t.ManagerId, SampleRoles.Manager, new() { ["zoneinfo"] = "Asia/Tokyo" });
        var chicago = WithClaims(t, t.ManagerId, SampleRoles.Manager, new() { ["zoneinfo"] = "America/Chicago" });
        var now = DateTimeOffset.UtcNow;
        DateOnly Today(string zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);
        var (tokyoToday, chicagoToday) = (Today("Asia/Tokyo"), Today("America/Chicago"));

        var released = new Dictionary<Guid, DateOnly>();
        foreach (var day in new[] { tokyoToday, chicagoToday, tokyoToday.AddDays(-1), chicagoToday.AddDays(-7) })
        {
            var id = await t.ProductAsync("p" + Guid.NewGuid().ToString("N")[..8], t.ManagerId);
            await (await t.Manager.PatchJson(Http.DataUrl(Product.EntityId, id), $$"""{"releasedOn":"{{day:yyyy-MM-dd}}"}""")).Json();
            released[id] = day;
        }
        HashSet<Guid> On(params DateOnly[] days) => [.. released.Where(r => days.Contains(r.Value)).Select(r => r.Key)];
        const string ThisDay = """{"filter":{"field":"ReleasedOn","op":"inPeriod","period":"today"}}""";

        Assert.Equal(On(tokyoToday), await tokyo.Ids(Product.EntityId, ThisDay));
        Assert.Equal(On(chicagoToday), await chicago.Ids(Product.EntityId, ThisDay));
        // An explicit request zone (a dashboard in the organization's zone) overrides the viewer's.
        Assert.Equal(On(chicagoToday), await tokyo.Ids(Product.EntityId,
            """{"timeZone":"America/Chicago","filter":{"field":"ReleasedOn","op":"inPeriod","period":"today"}}"""));
        Assert.Equal(On(tokyoToday, tokyoToday.AddDays(-1)), await tokyo.Ids(Product.EntityId,
            """{"filter":{"field":"ReleasedOn","op":"inPeriod","period":"lastNDays","days":2}}"""));
        Assert.Equal(On(chicagoToday), await chicago.Ids(Product.EntityId,
            """{"filter":{"field":"ReleasedOn","op":"eq","var":"today"}}"""));

        await (await tokyo.PostJson(Http.QueryUrl(Product.EntityId), """{"timeZone":"Nowhere/Land"}""")).Problem(HttpStatusCode.BadRequest);
        await (await tokyo.PostJson(Http.QueryUrl(Product.EntityId),
            """{"filter":{"field":"ReleasedOn","op":"inPeriod","period":"lastNDays"}}""")).Problem(HttpStatusCode.BadRequest);
        await (await tokyo.PostJson(Http.QueryUrl(Product.EntityId),
            """{"filter":{"field":"ReleasedOn","op":"inPeriod","period":"fortnight"}}""")).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PostgresSessions_RunInUtc()
    {
        var runtime = stack.Factory.Services.GetRequiredService<KeelRuntime>();
        await using var connection = await runtime.Postgres.DataSource.DataSource.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SHOW TimeZone", connection);
        Assert.Equal("UTC", await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task SixHourBuckets_FollowTheLocalWallClock_AcrossTheSpringChange()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var now = DateTimeOffset.UtcNow;
        // The most recent spring change (last Sunday of March, local midnight 23:00Z) inside the telemetry TTL.
        var start = SpringChange(now.Year);
        if (start.AddDays(1) > now) start = SpringChange(now.Year - 1);
        Assert.Equal(TimeSpan.FromHours(1), berlin.GetUtcOffset(start));
        Assert.Equal(TimeSpan.FromHours(2), berlin.GetUtcOffset(start.AddHours(23)));

        var t = new Tenant(stack);
        var device = Guid.CreateVersion7();
        var rows = Enumerable.Range(0, 23).Select(h =>
            $$"""{"deviceId":"{{device}}","metric":"m","value":1,"quality":1,"timestamp":"{{start.AddHours(h).UtcDateTime:O}}"}""");
        var ingest = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        await (await ingest.PostJson($"/api/telemetry/{SensorReading.EntityId}", "[" + string.Join(',', rows) + "]")).Json(HttpStatusCode.Accepted);

        var body = $$"""{"from":"{{start.UtcDateTime:O}}","to":"{{start.AddHours(23).UtcDateTime:O}}","bucket":"6h","timeZone":"Europe/Berlin","series":[{"field":"Value","fn":"count"}]}""";
        var result = await (await ingest.PostJson($"/api/telemetry/{SensorReading.EntityId}/series", body)).Json();
        // Local [00-06) has five hours (02:00 does not exist), then three full six-hour buckets.
        Assert.Equal("[5,6,6,6]", Assert.Single(result.GetProperty("series").EnumerateArray()).GetProperty("count").GetRawText());

        var weekBody = $$"""{"from":"{{start.AddDays(-6).UtcDateTime:O}}","to":"{{start.AddDays(8).UtcDateTime:O}}","bucket":"1w","timeZone":"Europe/Berlin","series":[{"field":"Value","fn":"count"}]}""";
        var weeks = await (await ingest.PostJson($"/api/telemetry/{SensorReading.EntityId}/series", weekBody)).Json();
        // Monday weeks: the Sunday of the change closes its week; every reading lands in it.
        var counts = Assert.Single(weeks.GetProperty("series").EnumerateArray()).GetProperty("count").EnumerateArray().Select(c => c.GetInt32()).ToList();
        Assert.Equal(23, counts.Sum());
        Assert.Single(counts, c => c > 0);

        static DateTimeOffset SpringChange(int year)
        {
            var day = new DateTime(year, 3, 31);
            while (day.DayOfWeek != DayOfWeek.Sunday) day = day.AddDays(-1);
            return new DateTimeOffset(day.AddHours(-1), TimeSpan.Zero);
        }
    }
}
