using Keel.Data.ClickHouse;
using Keel.Tooling;

namespace Keel.Data.Tests.ClickHouse;

/// <summary>
/// ADR-8 defense in depth: the restricted host user created by <c>keel ch apply</c> reads telemetry only through the
/// <see cref="ClickHouseTenantPolicy"/> row policy, i.e. only the tenant named by the per-query setting.
/// </summary>
public sealed class TenantPolicyTests(ClickHouseFixture ch)
{
    private static readonly string Table = ClickHouseDdl.TableName(Signal.Descriptor);
    private static readonly DateTimeOffset T0 = ClickHouseTests.RecentDay.AddHours(6); // recent enough for Signal's 30-day TTL

    private async Task<(CriteriaContext A, CriteriaContext B)> SeedAsync()
    {
        var a = NewContext();
        var b = NewContext();
        await ClickHouseTests.InsertAsync(ch.Client, a, Enumerable.Range(0, 3).Select(i => ClickHouseTests.Full(Guid.CreateVersion7(), T0.AddMinutes(i))));
        await ClickHouseTests.InsertAsync(ch.Client, b, Enumerable.Range(0, 5).Select(i => ClickHouseTests.Full(Guid.CreateVersion7(), T0.AddMinutes(i))));
        return (a, b);
    }

    private static string CountOf(params CriteriaContext[] tenants) =>
        $"SELECT count() FROM {Table} WHERE tenant_id IN ({string.Join(", ", tenants.Select(t => $"toUUID('{t.TenantId:D}')"))})";

    [Fact]
    public async Task Without_the_setting_the_host_user_sees_no_rows()
    {
        var (a, b) = await SeedAsync();
        Assert.Equal("8", await ch.Client.QueryScalarAsync(CountOf(a, b))); // the admin user has no policy
        Assert.Equal("0", await ch.HostClient.QueryScalarAsync(CountOf(a, b)));
        Assert.Equal("0", await ch.HostClient.QueryScalarAsync(CountOf(a, b), default, new KeyValuePair<string, string>(ClickHouseTenantPolicy.SettingName, "not-a-guid")));
    }

    [Fact]
    public async Task With_another_tenants_setting_only_that_tenant_is_visible()
    {
        var (a, b) = await SeedAsync();
        // A statement that "forgot" its tenant predicate still returns only the tenant of the setting.
        Assert.Equal("5", await ch.HostClient.QueryScalarAsync(CountOf(a, b), default, ClickHouseTenantPolicy.Setting(b.TenantId)));
        Assert.Equal("0", await ch.HostClient.QueryScalarAsync(CountOf(a), default, ClickHouseTenantPolicy.Setting(b.TenantId)));
        Assert.Equal("3", await ch.HostClient.QueryScalarAsync(CountOf(a, b), default, ClickHouseTenantPolicy.Setting(a.TenantId)));
        // A SETTINGS clause cannot be smuggled in through parameters; the executor's compiled statements stay in their tenant.
        var request = new QueryRequest { From = T0.AddHours(-1), To = T0.AddHours(1), Take = 100 };
        using var doc = await Json(w => ch.HostExecutor.QueryAsync(Signal.Descriptor, request, Admin(Signal.Descriptor), a, w));
        Assert.Equal(3, doc.RootElement.GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task Host_user_is_limited_to_telemetry_select_and_insert()
    {
        Assert.Contains($"'{ClickHouseFixture.HostUser}' is restricted", ch.ApplyOutput);
        var denied = await Assert.ThrowsAsync<ClickHouseException>(() => ch.HostClient.QueryScalarAsync("SELECT count() FROM system.row_policies"));
        Assert.Equal(497, denied.Code); // ACCESS_DENIED
        await Assert.ThrowsAsync<ClickHouseException>(() => ch.HostClient.ExecuteAsync($"DROP TABLE {Table}"));
        await Assert.ThrowsAsync<ClickHouseException>(() => ch.HostClient.ExecuteAsync("CREATE DATABASE keel_policy_probe"));
        // Inserts work (row policies filter reads only; the tenant is stamped by RowBinarySink).
        var c = NewContext();
        await ClickHouseTests.InsertAsync(ch.HostClient, c, [ClickHouseTests.Full(Guid.CreateVersion7(), T0)]);
        Assert.Equal("1", await ch.HostClient.QueryScalarAsync(CountOf(c), default, ClickHouseTenantPolicy.Setting(c.TenantId)));
        var policies = await ch.Client.QueryScalarAsync(
            $"SELECT groupArray(short_name) FROM system.row_policies WHERE database = '{Signal.Descriptor.Schema}' AND table = '{Signal.Descriptor.Table}'");
        Assert.Equal($"['{ClickHouseTenantPolicy.PolicyName}']", policies);
    }

    [Fact]
    public async Task Ch_apply_is_idempotent_and_keeps_the_policy()
    {
        var settings = new KeelSettings(new Dictionary<string, string?>
        {
            [KeelSettings.Keys.ClickHouseEndpoint] = ch.Endpoint.ToString(),
            [KeelSettings.Keys.ClickHouseAdminUser] = "keel",
            [KeelSettings.Keys.ClickHouseAdminPassword] = "keel-pw",
            [KeelSettings.Keys.ClickHouseUser] = ClickHouseFixture.HostUser,
            [KeelSettings.Keys.ClickHousePassword] = ClickHouseFixture.HostPassword,
        });
        var output = new StringWriter();
        Assert.Equal(0, await KeelCommands.RunAsync(["keel", "ch", "apply"], Registry, settings, output));
        var (a, _) = await SeedAsync();
        Assert.Equal("3", await ch.HostClient.QueryScalarAsync(CountOf(a), default, ClickHouseTenantPolicy.Setting(a.TenantId)));

        // A restricted user without a password is a configuration error, not a silent downgrade.
        var missing = new KeelSettings(new Dictionary<string, string?>
        {
            [KeelSettings.Keys.ClickHouseEndpoint] = ch.Endpoint.ToString(),
            [KeelSettings.Keys.ClickHouseAdminUser] = "keel",
            [KeelSettings.Keys.ClickHouseAdminPassword] = "keel-pw",
            [KeelSettings.Keys.ClickHouseUser] = "keel_other",
        });
        output = new StringWriter();
        Assert.Equal(1, await KeelCommands.RunAsync(["keel", "ch", "apply"], Registry, missing, output));
        Assert.Contains("is required for the restricted user 'keel_other'", output.ToString());
    }

    [Fact]
    public void Statements_quote_names_and_escape_the_password()
    {
        var statements = ClickHouseTenantPolicy.Statements(Registry, "u`x", "p'w\\d");
        Assert.Equal("CREATE USER IF NOT EXISTS `u\\`x` IDENTIFIED WITH sha256_password BY 'p\\'w\\\\d'", statements[0]);
        Assert.Contains(statements, s => s.StartsWith("CREATE ROW POLICY OR REPLACE `keel_tenant_isolation` ON `probe`.`signal` AS PERMISSIVE FOR SELECT USING "
            + ClickHouseTenantPolicy.Filter, StringComparison.Ordinal));
    }
}
