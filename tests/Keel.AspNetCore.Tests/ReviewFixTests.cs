using Keel.Data.Postgres.Ddl;
using Keel.Runtime.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// Stage-D review findings through the real host: text no store can hold is a 400 (not a 500), telemetry ingest only accepts
/// times inside the server window (no unbounded partitions), and <c>/health/ready</c> reports schema drift.
/// </summary>
public sealed class ReviewFixTests(ApiFixture api)
{
    private const string Ingest = $"/api/telemetry/{SensorReading.EntityId}";

    [Theory]
    [InlineData("""{"filter":{"field":"Name","op":"eq","value":"a\u0000b"}}""")]
    [InlineData("""{"filter":{"field":"Name","op":"contains","value":"\ud800"}}""")]
    [InlineData("""{"filter":{"field":"Na\udc00me","op":"isNull"}}""")]
    public async Task Queries_with_nul_or_lone_surrogates_are_400(string body)
    {
        var t = new Tenant(api);
        await (await t.Manager.PostJson($"/api/data/{Product.EntityId}/query", body)).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Lookups_and_bodies_with_nul_or_lone_surrogates_are_400_and_store_nothing()
    {
        var t = new Tenant(api);
        Assert.Equal(KeelText.NotStorableMessage,
            await (await t.Manager.GetAsync($"/api/data/{Category.EntityId}/lookup?search=a%00b")).Problem(HttpStatusCode.BadRequest));
        foreach (var name in new[] { @"a\u0000b", @"a\ud800", @"\udfff" })
            Assert.EndsWith(KeelText.NotStorableMessage, await (await t.Manager.PostJson($"/api/data/{Category.EntityId}",
                $$"""{"name":"{{name}}","code":"C"}""")).Problem(HttpStatusCode.BadRequest));
        var id = await t.CategoryAsync("ok");
        await (await t.Manager.PatchJson($"/api/data/{Category.EntityId}/{id}", """{"name":"x\u0000"}""")).Problem(HttpStatusCode.BadRequest);
        var rows = await (await t.Manager.PostJson($"/api/data/{Category.EntityId}/query", "{}")).Json();
        Assert.Equal(["ok"], rows.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Name").GetString()));
    }

    [Theory]
    [InlineData("9999-12-31T00:00:00Z")]
    [InlineData("1970-01-01T00:00:00Z")]
    public async Task Ingest_outside_the_server_time_window_is_400_and_writes_nothing(string time)
    {
        var t = new Tenant(api);
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var now = DateTimeOffset.UtcNow;
        var body = $$"""
            [{"deviceId":"{{Guid.CreateVersion7()}}","metric":"m","value":1,"quality":0,"timestamp":"{{now:O}}"},
             {"deviceId":"{{Guid.CreateVersion7()}}","metric":"m","value":2,"quality":0,"timestamp":"{{time}}"}]
            """;
        var detail = await (await tina.PostJson(Ingest, body)).Problem(HttpStatusCode.BadRequest);
        Assert.StartsWith("Row 2: 'Timestamp' must be between ", detail);
        var range = $$"""{"from":"{{now.AddHours(-1):O}}","to":"{{now.AddHours(1):O}}"}""";
        Assert.Equal(0, (await (await tina.PostJson($"{Ingest}/query", range)).Json()).GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task Readiness_is_ok_when_the_schema_matches_the_model()
    {
        var response = await api.Anonymous().GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"status":"ok"}""", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Readiness_reports_a_database_whose_migrations_were_not_applied_and_fail_mode_stops_the_host()
    {
        var database = "unmigrated_" + Guid.NewGuid().ToString("N")[..10];
        await using (var connection = new NpgsqlConnection(api.AdminConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE {database}; GRANT CONNECT ON DATABASE {database} TO {PostgresDdl.AppRole};", connection);
            await command.ExecuteNonQueryAsync();
        }
        var appConnection = new NpgsqlConnectionStringBuilder(api.AppConnectionString) { Database = database }.ConnectionString;

        WebApplicationFactory<Program> Host(string mode) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(api.AppSettings).AddInMemoryCollection(
                new Dictionary<string, string?> { [KeelOptions.AppConnectionStringKey] = appConnection, ["Keel:Database:SchemaCheck"] = mode }));
        });

        await using (var warn = Host("warn"))
        {
            var response = await warn.CreateClient().GetAsync("/health/ready");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("""{"status":"schema-mismatch"}""", await response.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, (await warn.CreateClient().GetAsync("/health")).StatusCode); // liveness unaffected
        }
        await using (var fail = Host("fail"))
        {
            var ex = Assert.ThrowsAny<Exception>(() => fail.CreateClient());
            Assert.Contains("does not match the compiled model", ex.ToString());
        }
    }
}
