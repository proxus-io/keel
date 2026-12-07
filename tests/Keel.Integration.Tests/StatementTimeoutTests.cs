using System.Diagnostics;
using System.Net.Http.Headers;
using Keel.AspNetCore.Auth;
using Keel.Runtime;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Npgsql;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary><c>Keel:Database:StatementTimeout</c>: a statement that runs too long is cancelled by PostgreSQL and becomes a clean 503
/// problem (no SQL, table names or stack trace), and the host keeps serving.</summary>
public sealed class StatementTimeoutTests(KeelStack stack)
{
    [Fact]
    public async Task BlockedStatement_IsCancelled_AndMapsToACleanProblem()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = stack.Factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Keel:Database:StatementTimeout"] = "1" })));
        var t = new Tenant(stack);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            KeelDevTokens.Create(stack.Auth, t.ManagerId, t.Id, [SampleRoles.Manager]));

        // An exclusive lock held by another session makes the API's SELECT wait until statement_timeout cancels it.
        await using var admin = new NpgsqlConnection(stack.AdminConnectionString);
        await admin.OpenAsync(ct);
        await using (var tx = await admin.BeginTransactionAsync(ct))
        {
            await using (var lockCommand = new NpgsqlCommand("LOCK TABLE inventory.inspection IN ACCESS EXCLUSIVE MODE", admin, tx))
                await lockCommand.ExecuteNonQueryAsync(ct);

            var watch = Stopwatch.StartNew();
            var response = await client.PostJson(QueryUrl(Inspection.EntityId), "{}");
            var text = await response.Content.ReadAsStringAsync(ct);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"took {watch.Elapsed}");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            using var problem = JsonDocument.Parse(text);
            Assert.Equal(KeelTimeoutException.DefaultMessage, problem.RootElement.GetProperty("detail").GetString());
            Assert.Equal("timeout", problem.RootElement.GetProperty("code").GetString());
            Assert.False(string.IsNullOrEmpty(problem.RootElement.GetProperty("traceId").GetString()));
            foreach (var leak in new[] { "inspection", "statement", "57014", "Npgsql", " at ", "SELECT" })
                Assert.DoesNotContain(leak, text, StringComparison.OrdinalIgnoreCase);
            await tx.RollbackAsync(ct);
        }

        // The lock is gone: the same host answers normally (the connection went back to the pool clean).
        Assert.Equal(HttpStatusCode.OK, (await client.PostJson(QueryUrl(Inspection.EntityId), "{}")).StatusCode);
    }
}
