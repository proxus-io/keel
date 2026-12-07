using System.Net.Http.Headers;
using Keel.AspNetCore.Auth;
using Keel.AspNetCore.Schedules;
using Keel.Data.Postgres.Schedules;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// Scheduled reports over HTTP and against the database: owner-only visibility (RLS owner policy) with the administrators' tenant view,
/// runs as the OWNER with the owner's CURRENT roles (a lost permission pauses the schedule, a recipient without access is skipped), the
/// claim of due schedules (<c>FOR UPDATE SKIP LOCKED</c>: parallel nodes never claim one occurrence twice; a schedule missed for hours
/// runs once) and the notification center.
/// </summary>
public sealed class ScheduleTests(ApiFixture api)
{
    /// <summary>Far beyond any real run time: the hosts' runners never claim schedules due then; the tests claim with this clock.</summary>
    private static readonly DateTimeOffset Future = new(2100, 1, 4, 0, 0, 0, TimeSpan.Zero);

    internal static HttpClient Named(HttpClient client, ApiFixture api, Guid tenant, Guid user, string name, string? email, params string[] roles)
    {
        var extra = email is null ? null : new Dictionary<string, string> { ["email"] = email };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            KeelDevTokens.Create(api.Auth, user, tenant, roles, name, extraClaims: extra));
        return client;
    }

    private HttpClient User(Guid tenant, Guid user, params string[] roles) => Named(api.Factory.CreateClient(), api, tenant, user, "U " + user.ToString("N")[..6], null, roles);

    internal static string ExportBody(string entity, string name, params Guid[] recipients) =>
        $$$"""{"kind":"report","name":"{{{name}}}","source":{"type":"export","entity":"{{{entity}}}","query":{}},"format":"xlsx","recurrence":{"type":"weekdays","time":"07:00","timeZone":"Europe/Berlin"},"recipients":[{{{string.Join(',', recipients.Select(r => $"\"{r}\""))}}}]}""";

    private async Task<long> AppCount(string sql, Guid tenant, Guid user, bool ownerScope = false)
    {
        await using var connection = new NpgsqlConnection(api.AppConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"SELECT set_config('app.tenant_id', '{tenant}', false), set_config('app.user_id', '{user}', false), set_config('app.owner_scope', '{(ownerScope ? "all" : "")}', false)",
            connection);
        await command.ExecuteNonQueryAsync();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task Admin(string sql)
    {
        await using var connection = new NpgsqlConnection(api.AdminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private KeelRuntime Runtime => api.Factory.Services.GetRequiredService<KeelRuntime>();

    [Fact]
    public async Task Schedules_AreTheOwners_AdministratorsSeeTheTenants_RlsEnforced()
    {
        var t = new Tenant(api);
        var owner = User(t.Id, t.ManagerId, SampleRoles.Manager);
        await (await owner.GetAsync("/api/me")).Json();
        var created = await (await owner.PostJson("/api/schedules", ExportBody(Supplier.EntityId, "Suppliers"))).Json(HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(("report", true, "Europe/Berlin"), (created.GetProperty("kind").GetString(), created.GetProperty("enabled").GetBoolean(),
            created.GetProperty("recurrence").GetProperty("timeZone").GetString()));
        Assert.True(created.GetProperty("nextRunAt").GetDateTimeOffset() > DateTimeOffset.UtcNow);

        var other = Guid.CreateVersion7();
        var viewer = User(t.Id, other, SampleRoles.Viewer);
        Assert.Equal(0, (await (await viewer.GetAsync("/api/schedules")).Json()).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/schedules/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.PostAsync($"/api/schedules/{id}/run", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/schedules?scope=tenant")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await User(Guid.CreateVersion7(), t.ManagerId, SampleRoles.Manager).GetAsync($"/api/schedules/{id}")).StatusCode);
        var admin = User(t.Id, Guid.CreateVersion7(), SampleRoles.Administrator);
        var all = await (await admin.GetAsync("/api/schedules?scope=tenant")).Json();
        Assert.Equal(id, Assert.Single(all.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        // The tables themselves: tenant isolation plus the owner policy (the framework's owner scope is the administrators' view).
        Assert.Equal(1, await AppCount("SELECT count(*) FROM keel.schedule", t.Id, t.ManagerId));
        Assert.Equal(0, await AppCount("SELECT count(*) FROM keel.schedule", t.Id, other));
        Assert.Equal(1, await AppCount("SELECT count(*) FROM keel.schedule", t.Id, other, ownerScope: true));
        Assert.Equal(0, await AppCount($"SELECT count(*) FROM keel.schedule WHERE id = '{id}'", Guid.CreateVersion7(), t.ManagerId, ownerScope: true));

        // Optimistic concurrency, input validation, deletion.
        var stale = new HttpRequestMessage(HttpMethod.Put, $"/api/schedules/{id}") { Content = new StringContent(ExportBody(Supplier.EntityId, "Renamed"), System.Text.Encoding.UTF8, "application/json") };
        stale.Headers.TryAddWithoutValidation("If-Match", "\"99\"");
        Assert.Equal(HttpStatusCode.Conflict, (await owner.SendAsync(stale)).StatusCode);
        var bad = await (await owner.PostJson("/api/schedules", ExportBody(Supplier.EntityId, "x").Replace("\"07:00\"", "\"25:00\""))).Json(HttpStatusCode.BadRequest);
        Assert.StartsWith("recurrence", Assert.Single(bad.GetProperty("errors").EnumerateObject()).Name);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/schedules/{id}")).StatusCode);
        Assert.Equal(0, await AppCount("SELECT count(*) FROM keel.schedule", t.Id, t.ManagerId));
    }

    [Fact]
    public async Task Creating_NeedsReadAccess_ToTheSource()
    {
        var t = new Tenant(api);
        var user = Guid.CreateVersion7();
        var operatorClient = User(t.Id, user, SampleRoles.TelemetryOperator);
        await (await operatorClient.GetAsync("/api/me")).Json();
        var response = await operatorClient.PostJson("/api/schedules", ExportBody(Supplier.EntityId, "Not mine to read"));
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest or HttpStatusCode.NotFound, response.StatusCode.ToString());
        Assert.Equal(0, await AppCount("SELECT count(*) FROM keel.schedule", t.Id, user));
    }

    [Fact]
    public async Task Runs_AsTheOwner_WithCurrentRoles_LostAccessPauses_RecipientsWithoutAccessAreSkipped()
    {
        var t = new Tenant(api);
        var owner = User(t.Id, t.ManagerId, SampleRoles.Manager);
        await (await owner.GetAsync("/api/me")).Json();
        var weak = Guid.CreateVersion7();
        await (await User(t.Id, weak, SampleRoles.TelemetryOperator).GetAsync("/api/me")).Json();
        await (await owner.PostJson($"/api/data/{Supplier.EntityId}", """{"name":"Scheduled Supplier"}""")).Json(HttpStatusCode.Created);
        var id = (await (await owner.PostJson("/api/schedules", ExportBody(Supplier.EntityId, "Suppliers", weak))).Json(HttpStatusCode.Created))
            .GetProperty("id").GetGuid();

        var run = await (await owner.PostAsync($"/api/schedules/{id}/run", null)).Json();
        Assert.Equal(("ok", 1), (run.GetProperty("status").GetString(), run.GetProperty("notifications").GetInt32()));
        Assert.Contains("skipped", run.GetProperty("message").GetString());
        var inbox = await (await owner.GetAsync("/api/notifications")).Json();
        Assert.Equal(1, inbox.GetProperty("unread").GetInt64());
        var entry = Assert.Single(inbox.GetProperty("items").EnumerateArray());
        var file = entry.GetProperty("file");
        Assert.EndsWith(".xlsx", file.GetProperty("fileName").GetString());
        var download = await owner.GetAsync($"/api/files/{file.GetProperty("id").GetGuid()}");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal((byte)'P', (await download.Content.ReadAsByteArrayAsync())[0]); // a ZIP (XLSX)
        // The file is the owner's: another user of the tenant cannot download it, the skipped recipient got nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await User(t.Id, weak, SampleRoles.TelemetryOperator).GetAsync($"/api/files/{file.GetProperty("id").GetGuid()}")).StatusCode);
        Assert.Equal(0, (await (await User(t.Id, weak, SampleRoles.TelemetryOperator).GetAsync("/api/notifications")).Json()).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostJson("/api/notifications/read", """{"all":true}""")).StatusCode);
        Assert.Equal(0, (await (await owner.GetAsync("/api/notifications")).Json()).GetProperty("unread").GetInt64());

        // The owner's roles change (the directory records the roles of their latest token): the next run pauses instead of delivering.
        await (await User(t.Id, t.ManagerId, SampleRoles.TelemetryOperator).GetAsync("/api/me")).Json();
        var admin = User(t.Id, Guid.CreateVersion7(), SampleRoles.Administrator);
        var paused = await (await admin.PostAsync($"/api/schedules/{id}/run", null)).Json();
        Assert.Equal("paused", paused.GetProperty("status").GetString());
        var stored = await (await admin.GetAsync($"/api/schedules/{id}")).Json();
        Assert.Equal((false, "forbidden"), (stored.GetProperty("enabled").GetBoolean(), stored.GetProperty("pausedReason").GetString()));
        Assert.Equal(1, (await (await owner.GetAsync("/api/notifications")).Json()).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task ParallelNodes_ClaimAnOccurrenceOnce_AndMissedRuns_CatchUpOnce()
    {
        var t = new Tenant(api);
        var owner = User(t.Id, t.ManagerId, SampleRoles.Manager);
        await (await owner.GetAsync("/api/me")).Json();
        var body = ExportBody(Supplier.EntityId, "Every five minutes").Replace("""{"type":"weekdays","time":"07:00","timeZone":"Europe/Berlin"}""",
            """{"type":"interval","minutes":5}""");
        var id = (await (await owner.PostJson("/api/schedules", body)).Json(HttpStatusCode.Created)).GetProperty("id").GetGuid();
        // Three hours of missed occurrences (36) before "now".
        await Admin($"UPDATE keel.schedule SET next_run_at = '{Future.AddHours(-3):O}' WHERE id = '{id}'");

        var runtime = Runtime;
        var nodes = Enumerable.Range(0, 4).Select(_ => new PgScheduleStore(runtime.Postgres.DataSource)).ToList();
        var claims = await Task.WhenAll(nodes.Select(n => n.ClaimDueAsync(Future, 1000,
            s => runtime.NextRunAsync(s.TenantId, s.OwnerId, s.Recurrence, Future, CancellationToken.None))));
        Assert.Equal(1, claims.Sum(c => c.Count(s => s.Id == id)));
        var after = await runtime.ScheduleStore.GetAsync(Keel.Runtime.Query.CriteriaContext.For(
            new Keel.Security.CurrentUser(t.ManagerId, t.Id, "m", [SampleRoles.Manager]), DateTimeOffset.UtcNow), id, all: false);
        Assert.Equal(Future.AddMinutes(5), after!.NextRunAt);
        Assert.Equal(Future, after.LastRunAt);

        // Once claimed, the occurrence is gone: the same clock claims nothing more, the next grid point does.
        Assert.DoesNotContain((await nodes[0].ClaimDueAsync(Future, 1000, s => Task.FromResult<DateTimeOffset?>(Future.AddMinutes(5)))), s => s.Id == id);
        Assert.Contains(await nodes[1].ClaimDueAsync(Future.AddMinutes(5), 1000, s => Task.FromResult<DateTimeOffset?>(Future.AddMinutes(10))), s => s.Id == id);

        // A disabled schedule is never claimed.
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/api/schedules/{id}/pause", null)).StatusCode);
        await Admin($"UPDATE keel.schedule SET next_run_at = '{Future.AddHours(-1):O}' WHERE id = '{id}'");
        Assert.DoesNotContain(await nodes[2].ClaimDueAsync(Future, 1000, s => Task.FromResult<DateTimeOffset?>(Future.AddMinutes(5))), s => s.Id == id);
    }

    [Fact]
    public async Task Notifications_AreTheRecipients_Only()
    {
        var t = new Tenant(api);
        var user = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await Admin($"INSERT INTO keel.notification (tenant_id, user_id, kind, title, body) VALUES ('{t.Id}', '{user}', 'system', 'Hello', 'Body')");
        Assert.Equal(1, await AppCount("SELECT count(*) FROM keel.notification", t.Id, user));
        Assert.Equal(0, await AppCount("SELECT count(*) FROM keel.notification", t.Id, other));
        Assert.Equal(0, await AppCount("SELECT count(*) FROM keel.notification", Guid.CreateVersion7(), user, ownerScope: true));
        var list = await (await User(t.Id, user, SampleRoles.Viewer).GetAsync("/api/notifications")).Json();
        var id = Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await User(t.Id, other, SampleRoles.Viewer).DeleteAsync($"/api/notifications/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await User(t.Id, user, SampleRoles.Viewer).DeleteAsync($"/api/notifications/{id}")).StatusCode);
    }

    [Fact]
    public async Task Mcp_ListsTheCallersSchedules_AndRunsOne_AsTheOwner()
    {
        var t = new Tenant(api);
        var owner = User(t.Id, t.ManagerId, SampleRoles.Manager);
        await (await owner.GetAsync("/api/me")).Json();
        var id = (await (await owner.PostJson("/api/schedules", ExportBody(Supplier.EntityId, "Via MCP"))).Json(HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await using var host = McpClient.Host(api);
        var mcp = McpClient.For(api, host, t.ManagerId, t.Id, SampleRoles.Manager);
        var list = await mcp.Data("keel_schedules", """{"op":"list"}""");
        Assert.Equal(id, Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var run = await mcp.Data("keel_schedules", $$"""{"op":"run","id":"{{id}}"}""");
        Assert.Equal("ok", run.GetProperty("status").GetString());
        var other = McpClient.For(api, host, Guid.CreateVersion7(), t.Id, SampleRoles.Viewer);
        Assert.Equal(0, (await other.Data("keel_schedules", """{"op":"list"}""")).GetProperty("items").GetArrayLength());
        await other.Error("keel_schedules", $$"""{"op":"run","id":"{{id}}"}""");
    }

    [Fact]
    public async Task NextRuns_PreviewsWallTimes_InTheZone_WithDst()
    {
        var t = new Tenant(api);
        var json = await (await t.Manager.PostJson("/api/schedules/next-runs",
            """{"recurrence":{"type":"daily","time":"02:30","timeZone":"Europe/Berlin"}}""")).Json();
        Assert.Equal("Europe/Berlin", json.GetProperty("timeZone").GetString());
        Assert.Equal(5, json.GetProperty("runs").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await t.Manager.PostJson("/api/schedules/next-runs", """{"recurrence":{"type":"daily","time":"7"}}""")).StatusCode);
    }
}
