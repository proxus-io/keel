using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// Delivery through the outbox in a host with the dispatcher and a pickup-directory mail sender: a run commits the notification, the
/// owner's report file and one <c>keel.mail</c> outbox row per e-mail in one transaction (audited as <c>Keel.Schedule</c>); the dispatcher
/// hands the row to the mail handler, which writes the <c>.eml</c> with the XLSX attached. A user who opted out gets no e-mail.
/// </summary>
[Collection(OutboxCollection.Name)]
public sealed class ScheduleDeliveryTests(ApiFixture api)
{
    private async Task<long> AdminCount(string sql)
    {
        await using var connection = new NpgsqlConnection(api.AdminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Run_DeliversThroughTheOutbox_ToTheNotificationCenter_AndEmail()
    {
        var pickup = Path.Combine(AppContext.BaseDirectory, "scratch", "mail-" + Guid.NewGuid().ToString("N")[..8]);
        await using var host = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(api.AppSettings).AddInMemoryCollection(new Dictionary<string, string?>
            {
                [KeelOptions.DispatcherConnectionStringKey] = api.DispatcherConnectionString,
                ["Keel:Outbox:PollMilliseconds"] = "50",
                ["Keel:Mail:From"] = "reports@keel.example",
                ["Keel:Mail:PickupDirectory"] = pickup,
            }));
        });
        var tenant = Guid.CreateVersion7();
        var ownerId = Guid.CreateVersion7();
        var owner = ScheduleTests.Named(host.CreateClient(), api, tenant, ownerId, "Olga Owner", "olga@acme.example", SampleRoles.Manager);
        await (await owner.GetAsync("/api/me")).Json();
        Assert.True((await (await owner.GetAsync("/api/schedules/info")).Json()).GetProperty("mail").GetBoolean());
        await (await owner.PostJson($"/api/data/{Supplier.EntityId}", """{"name":"Mailed Supplier"}""")).Json(HttpStatusCode.Created);
        var id = (await (await owner.PostJson("/api/schedules", ScheduleTests.ExportBody(Supplier.EntityId, "Mailed suppliers")))
            .Json(HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var run = await (await owner.PostAsync($"/api/schedules/{id}/run", null)).Json();
        Assert.True(run.GetProperty("status").GetString() == "ok", run.ToString());
        var entry = Assert.Single((await (await owner.GetAsync("/api/notifications")).Json()).GetProperty("items").EnumerateArray());
        Assert.Equal(("report", id), (entry.GetProperty("kind").GetString(), entry.GetProperty("scheduleId").GetGuid()));

        var deadline = DateTime.UtcNow.AddSeconds(30);
        string[] files;
        while ((files = Directory.Exists(pickup) ? Directory.GetFiles(pickup, "*.eml") : []).Length == 0)
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("No e-mail was written to the pickup directory.");
            await Task.Delay(100);
        }
        // SmtpClient's pickup delivery creates the file before it finishes writing it: wait for the complete message.
        var file = Assert.Single(files);
        string eml;
        while (!(eml = await ReadSharedAsync(file)).Contains(".xlsx", StringComparison.Ordinal))
        {
            if (DateTime.UtcNow > deadline) break;
            await Task.Delay(100);
        }
        Assert.Contains("olga@acme.example", eml);
        Assert.Contains("reports@keel.example", eml);
        Assert.Contains(".xlsx", eml);
        Assert.Contains("multipart/mixed", eml);
        Assert.Equal(0, await AdminCount($"SELECT count(*) FROM keel.outbox WHERE tenant_id = '{tenant}' AND topic = 'keel.mail'"));
        Assert.True(await AdminCount($"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{tenant}' AND entity_id = 'Keel.Schedule' AND object_id = '{id}' AND op = 6") >= 1);
    }

    private static async Task<string> ReadSharedAsync(string path)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync();
        }
        catch (IOException) { return ""; }
    }
}
