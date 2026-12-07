namespace Keel.AspNetCore.Tests;

public sealed class TelemetryTests(ApiFixture api)
{
    private const string Ingest = $"/api/telemetry/{SensorReading.EntityId}";

    private static string Range(DateTimeOffset from, DateTimeOffset to, string extra = "") =>
        $$"""{"from":"{{from:O}}","to":"{{to:O}}"{{extra}}}""";

    [Fact]
    public async Task Ingest_Then_Query_TenantScoped()
    {
        var t = new Tenant(api);
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var device = Guid.CreateVersion7();
        var ts = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        var body = $$"""
            [{"deviceId":"{{device}}","metric":"temperature","value":21.5,"quality":192,"timestamp":"{{ts:O}}"},
             {"deviceId":"{{device}}","metric":"humidity","value":40,"quality":1,"timestamp":"{{ts.AddMinutes(1):O}}"}]
            """;
        tina.DefaultRequestHeaders.Add("Idempotency-Key", "batch-1");
        var ingested = await (await tina.PostJson(Ingest, body)).Json(HttpStatusCode.Accepted);
        Assert.Equal(2, ingested.GetProperty("rows").GetInt32());
        await (await tina.PostJson(Ingest, body)).Json(HttpStatusCode.Accepted); // same key ⇒ deduplicated block

        var range = Range(ts.AddHours(-1), ts.AddHours(1), ""","sort":[{"field":"Timestamp"}]""");
        var rows = await (await tina.PostJson($"{Ingest}/query", range)).Json();
        Assert.Equal(["temperature", "humidity"], rows.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Metric").GetString()));
        Assert.Equal(ts, rows.GetProperty("rows")[0].GetProperty("Timestamp").GetDateTimeOffset());

        var viaData = await (await tina.PostJson($"/api/data/{SensorReading.EntityId}/query", range)).Json();
        Assert.Equal(2, viaData.GetProperty("rows").GetArrayLength());
        var groups = await (await tina.PostJson($"{Ingest}/query", Range(ts.AddHours(-1), ts.AddHours(1), ""","groupBy":"Metric","aggregates":[{"field":"Value","fn":"avg"}]"""))).Json();
        Assert.Equal(2, groups.GetProperty("groups").GetArrayLength());

        var other = new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var none = await (await other.PostJson($"{Ingest}/query", range)).Json();
        Assert.Equal(0, none.GetProperty("rows").GetArrayLength());
    }

    /// <summary>Security review core-6 / http-7: the Idempotency-Key is scoped to (tenant, user, entity) — another user of the same tenant
    /// cannot pre-poison a key so that a later legitimate batch is deduplicated away.</summary>
    [Fact]
    public async Task IdempotencyKey_IsScopedToTheUser()
    {
        var t = new Tenant(api);
        var mallory = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var ts = new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);
        string Body(string metric) =>
            $$"""[{"deviceId":"{{Guid.CreateVersion7()}}","metric":"{{metric}}","value":1,"quality":1,"timestamp":"{{ts:O}}"}]""";
        foreach (var client in new[] { mallory, tina }) client.DefaultRequestHeaders.Add("Idempotency-Key", "nightly-42");
        await (await mallory.PostJson(Ingest, Body("poison"))).Json(HttpStatusCode.Accepted);
        await (await tina.PostJson(Ingest, Body("legit"))).Json(HttpStatusCode.Accepted);
        await (await tina.PostJson(Ingest, Body("legit"))).Json(HttpStatusCode.Accepted); // her own retry is still deduplicated

        var rows = await (await tina.PostJson($"{Ingest}/query", Range(ts.AddHours(-1), ts.AddHours(1)))).Json();
        Assert.Equal(["legit", "poison"], rows.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Metric").GetString()).Order());
    }

    [Fact]
    public async Task Permissions_And_Validation()
    {
        var t = new Tenant(api);
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        var now = DateTimeOffset.UtcNow;
        await (await tina.PostJson($"{Ingest}/query", "{}")).Problem(HttpStatusCode.BadRequest);                      // From/To required
        await (await tina.PostJson($"{Ingest}/query", Range(now.AddDays(-40), now))).Problem(HttpStatusCode.BadRequest); // > 31 days
        await (await viewer.PostJson($"{Ingest}/query", Range(now.AddDays(-1), now))).Problem(HttpStatusCode.Forbidden);
        await (await viewer.PostJson(Ingest, "[]")).Problem(HttpStatusCode.Forbidden);
        await (await tina.PostJson(Ingest, """{"metric":"x"}""")).Problem(HttpStatusCode.BadRequest);               // not an array
        await (await tina.PostJson(Ingest, """[{"metric":"x","value":1}]""")).Problem(HttpStatusCode.BadRequest);   // required members
        await (await tina.PostJson($"/api/telemetry/{Product.EntityId}", "[]")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(0, (await (await tina.PostJson(Ingest, "[]")).Json(HttpStatusCode.Accepted)).GetProperty("rows").GetInt32());
    }
}
