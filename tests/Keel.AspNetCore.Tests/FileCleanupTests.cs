using System.Net.Http.Headers;
using Keel.AspNetCore.Auth;
using Keel.Runtime.Files;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Keel.AspNetCore.Tests.FileTestData;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// Orphan cleanup through the outbox (consumer <c>keel.files.cleanup</c>, registered when the dispatcher is configured) and the
/// antivirus hook: infected uploads leave no row and no blob.
/// </summary>
/// <remarks>Same collection as the other dispatcher tests: a running dispatcher claims every tenant's rows of its consumers.</remarks>
[Collection(OutboxCollection.Name)]
public sealed class FileCleanupTests(ApiFixture api)
{
    private sealed class InfectedScanner : IFileScanner
    {
        public ValueTask<FileScanResult> ScanAsync(BlobKey key, Stream content, FileFacts facts, CancellationToken ct) =>
            ValueTask.FromResult(facts.FileName.Contains("eicar", StringComparison.Ordinal) ? FileScanResult.Infected : FileScanResult.Clean);
    }

    private async Task<string> AdminScalar(string sql)
    {
        await using var connection = new NpgsqlConnection(api.AdminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private static async Task Until(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Timed out waiting for " + what);
            await Task.Delay(100);
        }
    }

    private WebApplicationFactory<Program> Host(Dictionary<string, string?> settings, Action<IServiceCollection>? services = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(api.AppSettings).AddInMemoryCollection(settings));
            if (services is not null) b.ConfigureTestServices(services);
        });

    private HttpClient Client(WebApplicationFactory<Program> host, Guid user, Guid tenant)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KeelDevTokens.Create(api.Auth, user, tenant, [SampleRoles.Manager]));
        return client;
    }

    [Fact]
    public async Task ExpiredUploads_AndDetachedFiles_AreRemovedByTheOutboxConsumer_AttachedOnesStay()
    {
        await using var host = Host(new()
        {
            [KeelOptions.DispatcherConnectionStringKey] = api.DispatcherConnectionString,
            ["Keel:Outbox:PollMilliseconds"] = "50",
            ["Keel:Files:PendingTtlHours"] = "0.0003", // ≈ 1 s
            ["Keel:Files:DetachedGraceHours"] = "0",
        });
        var tenant = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var client = Client(host, user, tenant);
        var orphan = await client.UploadId(Product.EntityId, nameof(Product.PhotoId), Png, "orphan.png");
        var kept = await client.UploadId(Product.EntityId, nameof(Product.PhotoId), Png, "kept.png");
        var product = (await (await client.PostJson($"/api/data/{Product.EntityId}",
            $$"""{"name":"Kept","sku":"K-1","price":1,"cost":1,"ownerId":"{{user}}","photoId":"{{kept}}"}""")).Json(HttpStatusCode.Created))
            .GetProperty("Id").GetGuid();

        await Until(async () => await AdminScalar($"SELECT count(*) FROM keel.file WHERE id = '{orphan}'") == "0", "the expired upload");
        Assert.False(File.Exists(BlobPath(api.FilesRoot, tenant, orphan)));
        // The attached file's expire event was a no-op.
        await Until(async () => await AdminScalar($"SELECT count(*) FROM keel.outbox WHERE tenant_id = '{tenant}'") == "0", "the outbox to drain");
        Assert.Equal("1", await AdminScalar($"SELECT state FROM keel.file WHERE id = '{kept}'"));
        Assert.True(File.Exists(BlobPath(api.FilesRoot, tenant, kept)));

        // Cleared: detached, then removed after the (zero) grace period.
        await (await client.PatchJson($"/api/data/{Product.EntityId}/{product}", """{"photoId":null}""")).Json();
        await Until(async () => await AdminScalar($"SELECT count(*) FROM keel.file WHERE id = '{kept}'") == "0", "the detached file");
        Assert.False(File.Exists(BlobPath(api.FilesRoot, tenant, kept)));
    }

    [Fact]
    public async Task InfectedUploads_AreRejected_WithoutRowOrBlob()
    {
        await using var host = Host([], s => s.AddSingleton<IFileScanner>(new InfectedScanner()));
        var tenant = Guid.CreateVersion7();
        var client = Client(host, Guid.CreateVersion7(), tenant);
        var response = await client.Upload(Product.EntityId, nameof(Product.PhotoId), Png, "eicar.png");
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"code\":\"keel.file.rejected\"", text);
        Assert.Contains("The file was rejected.", text);
        Assert.Equal("0", await AdminScalar($"SELECT count(*) FROM keel.file WHERE tenant_id = '{tenant}'"));
        var tenantDir = Path.Combine(api.FilesRoot, tenant.ToString("N"));
        Assert.True(!Directory.Exists(tenantDir) || Directory.GetFiles(tenantDir, "*", SearchOption.AllDirectories).Length == 0);
        // Clean files still pass.
        await client.UploadId(Product.EntityId, nameof(Product.PhotoId), Png, "clean.png");
    }
}
