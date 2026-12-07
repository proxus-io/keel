using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>(8) Telemetry (ClickHouse): mandatory and bounded time range, tenant isolation over the 2 × 50 000 seeded readings,
/// role checks, and ingest by the TelemetryOperator.</summary>
public sealed class TelemetryLeakTests(KeelStack stack)
{
    private const string Url = $"/api/telemetry/{SensorReading.EntityId}";
    private const string QueryPath = Url + "/query";
    private const int SeededPerTenant = 50_000;

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static string Range(DateTimeOffset from, DateTimeOffset to, string extra = "") =>
        $$"""{"from":"{{from.UtcDateTime:O}}","to":"{{to.UtcDateTime:O}}"{{extra}}}""";

    /// <summary>Covers every seeded reading (the seed spans ~7 days before the current hour) within the 31-day limit.</summary>
    private static string Seeded(string extra = "") => Range(Now.AddDays(-10), Now.AddHours(2), extra);

    private HttpClient OperatorB => stack.Client(Guid.CreateVersion7(), DemoTenants.TenantB, SampleRoles.TelemetryOperator);

    private static long Count(JsonElement result) => Assert.Single(result.Groups()).GetProperty("count").GetInt64();

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"from":"2026-12-01T00:00:00Z"}""")]
    [InlineData("""{"to":"2026-12-01T00:00:00Z"}""")]
    [InlineData("""{"from":"2026-12-01T00:00:00Z","to":"2026-12-01T00:00:00Z"}""")]
    [InlineData("""{"from":"2026-12-02T00:00:00Z","to":"2026-12-01T00:00:00Z"}""")]
    [InlineData("""{"aggregates":[{"field":"Value","fn":"count"}]}""")]
    public async Task MissingOrEmptyTimeRange_Is400(string body)
    {
        await (await stack.Tina.PostJson(QueryPath, body)).Problem(HttpStatusCode.BadRequest);
        await (await stack.Tina.PostJson(QueryUrl(SensorReading.EntityId), body)).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RangeAboveMaximum_Is400()
    {
        var detail = await (await stack.Tina.PostJson(QueryPath, Range(Now.AddDays(-31).AddMinutes(-1), Now))).Problem(HttpStatusCode.BadRequest);
        Assert.Contains("exceeds the maximum of 31 days", detail);
        await (await stack.Tina.PostJson(QueryPath, Range(Now.AddDays(-31), Now, ""","take":1"""))).Json();     // exactly 31 days is fine
        // Grouped (rollup) queries have their own, larger window.
        await (await stack.Tina.PostJson(QueryPath, Range(Now.AddDays(-367), Now, ""","groupBy":"Metric" """))).Problem(HttpStatusCode.BadRequest);
        await (await stack.Tina.PostJson(QueryPath, Range(Now.AddDays(-100), Now, ""","groupBy":"Metric" """))).Json();
    }

    [Fact]
    public async Task Counts_AreTenantScoped()
    {
        var count = ""","aggregates":[{"field":"Value","fn":"count"}]""";
        Assert.Equal(SeededPerTenant, Count(await (await stack.Tina.PostJson(QueryPath, Seeded(count))).Json()));
        Assert.Equal(SeededPerTenant, Count(await (await OperatorB.PostJson(QueryPath, Seeded(count))).Json()));
        Assert.Equal(0, Count(await (await new Tenant(stack).As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator).PostJson(QueryPath, Seeded(count))).Json()));
    }

    [Fact]
    public async Task RowsAndGroups_ContainOnlyOwnTenantDevices()
    {
        var devicesA = await stack.Tina.Ids(Device.EntityId);
        var devicesB = await OperatorB.Ids(Device.EntityId);
        Assert.Equal(5, devicesA.Count);
        Assert.Empty(devicesA.Intersect(devicesB));

        var groups = await (await stack.Tina.PostJson(QueryPath, Seeded(""","groupBy":"DeviceId" """))).Json();
        Assert.Equal(devicesA, groups.Groups().Select(g => g.GetProperty("key").GetGuid()).ToHashSet());

        var rows = await (await stack.Tina.PostJson(QueryPath, Seeded(""","take":1000,"sort":[{"field":"Timestamp","desc":true}]"""))).Json();
        Assert.Equal(1000, rows.GetProperty("rows").GetArrayLength());
        Assert.All(rows.GetProperty("rows").EnumerateArray(), r => Assert.Contains(r.GetProperty("DeviceId").GetGuid(), devicesA));

        // IDOR: naming another tenant's device finds nothing.
        var foreign = devicesB.First();
        var filter = $$$""","filter":{"field":"DeviceId","op":"eq","value":"{{{foreign}}}"},"aggregates":[{"field":"Value","fn":"count"}]""";
        Assert.Equal(0, Count(await (await stack.Tina.PostJson(QueryPath, Seeded(filter))).Json()));
        Assert.Equal(10_000, Count(await (await OperatorB.PostJson(QueryPath, Seeded(filter))).Json()));
    }

    [Fact]
    public async Task RolesWithoutTelemetryRead_AreDenied()
    {
        foreach (var client in new[] { stack.Victor, stack.Alice })
        {
            await (await client.PostJson(QueryPath, Seeded())).Problem(HttpStatusCode.Forbidden);
            await (await client.PostJson(QueryUrl(SensorReading.EntityId), Seeded())).Problem(HttpStatusCode.Forbidden);
            await (await client.PostJson(QueryPath, Seeded(""","groupBy":"Metric" """))).Problem(HttpStatusCode.Forbidden);
            await (await client.PostJson(Url, "[]")).Problem(HttpStatusCode.Forbidden);
        }
    }

    [Fact]
    public async Task TelemetryOperator_Ingest_IsAcceptedAndStaysInItsTenant()
    {
        var t = new Tenant(stack);
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var device = Guid.CreateVersion7();
        var ts = new DateTimeOffset(Now.UtcDateTime.Date, TimeSpan.Zero).AddHours(-3);
        var body = $$"""
            [{"deviceId":"{{device}}","metric":"temperature","value":20.5,"quality":192,"timestamp":"{{ts:O}}"},
             {"deviceId":"{{device}}","metric":"temperature","value":21.5,"quality":192,"timestamp":"{{ts.AddMinutes(1):O}}"},
             {"deviceId":"{{device}}","metric":"humidity","value":40,"quality":1,"timestamp":"{{ts.AddMinutes(2):O}}"}]
            """;
        Assert.Equal(3, (await (await tina.PostJson(Url, body)).Json(HttpStatusCode.Accepted)).GetProperty("rows").GetInt32());

        var rows = await (await tina.PostJson(QueryPath, Range(ts.AddHours(-1), ts.AddHours(1)))).Json();
        Assert.Equal(3, rows.GetProperty("rows").GetArrayLength());
        var avg = await (await tina.PostJson(QueryPath, Range(ts.AddHours(-1), ts.AddHours(1), ""","groupBy":"Metric","aggregates":[{"field":"Value","fn":"avg"}]"""))).Json();
        Assert.Equal(21.0, avg.Groups().Single(g => g.GetProperty("key").GetString() == "temperature").GetProperty("aggregates").GetProperty("Avg(Value)").GetDouble());

        var filter = $$$""","filter":{"field":"DeviceId","op":"eq","value":"{{{device}}}"},"aggregates":[{"field":"Value","fn":"count"}]""";
        Assert.Equal(0, Count(await (await stack.Tina.PostJson(QueryPath, Seeded(filter))).Json()));
        Assert.Equal(0, Count(await (await OperatorB.PostJson(QueryPath, Seeded(filter))).Json()));
    }

    [Theory]
    [InlineData("tenant_id")]
    [InlineData("tenantId")]
    public async Task Ingest_CannotChooseTheTenant(string name)
    {
        var t = new Tenant(stack);
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var body = $$"""[{"deviceId":"{{Guid.CreateVersion7()}}","metric":"m","value":1,"quality":1,"timestamp":"{{Now:O}}","{{name}}":"{{DemoTenants.TenantA}}"}]""";
        Assert.Contains(string.Format(UnknownField, name), await (await tina.PostJson(Url, body)).Problem(HttpStatusCode.BadRequest));
        var count = ""","aggregates":[{"field":"Value","fn":"count"}]""";
        Assert.Equal(SeededPerTenant, Count(await (await stack.Tina.PostJson(QueryPath, Seeded(count))).Json()));
    }
}
