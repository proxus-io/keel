using Keel.Data.ClickHouse;
using Keel.Tooling;
using Testcontainers.ClickHouse;

namespace Keel.Data.Tests;

/// <summary>
/// clickhouse/clickhouse-server:26.8; the telemetry schema is created with <c>keel ch apply</c> as the access-management user
/// <c>keel</c> (<see cref="Client"/>/<see cref="Executor"/>), which also creates the host's restricted user <see cref="HostUser"/>
/// with tenant row policies (<see cref="HostClient"/>/<see cref="HostExecutor"/>).
/// </summary>
public sealed class ClickHouseFixture : IAsyncLifetime
{
    private readonly ClickHouseContainer _container = new ClickHouseBuilder("clickhouse/clickhouse-server:26.8")
        .WithUsername("keel").WithPassword("keel-pw").WithEnvironment("CLICKHOUSE_DEFAULT_ACCESS_MANAGEMENT", "1").Build();

    public const string HostUser = "keel_host", HostPassword = "host'pw\\x"; // exercises literal escaping

    private readonly HttpClient _http = new();

    public ClickHouseClient Client { get; private set; } = null!;
    public ClickHouseExecutor Executor { get; private set; } = null!;
    public ClickHouseClient HostClient { get; private set; } = null!;
    public ClickHouseExecutor HostExecutor { get; private set; } = null!;
    public string ApplyOutput { get; private set; } = "";
    public Uri Endpoint { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        Endpoint = new UriBuilder("http", _container.Hostname, _container.GetMappedPublicPort(ClickHouseBuilder.HttpPort)).Uri;
        Client = new ClickHouseClient(_http, new ClickHouseOptions { Endpoint = Endpoint, User = "keel", Password = "keel-pw" });
        Executor = new ClickHouseExecutor(Client, Ch);
        var output = new StringWriter();
        var settings = new KeelSettings(new Dictionary<string, string?>
        {
            [KeelSettings.Keys.ClickHouseEndpoint] = Endpoint.ToString(),
            [KeelSettings.Keys.ClickHouseAdminUser] = "keel",
            [KeelSettings.Keys.ClickHouseAdminPassword] = "keel-pw",
            [KeelSettings.Keys.ClickHouseUser] = HostUser,
            [KeelSettings.Keys.ClickHousePassword] = HostPassword,
        });
        Assert.True(await KeelCommands.RunAsync(["keel", "ch", "apply"], Registry, settings, output) == 0, output.ToString());
        ApplyOutput = output.ToString();
        HostClient = new ClickHouseClient(_http, new ClickHouseOptions { Endpoint = Endpoint, User = HostUser, Password = HostPassword });
        HostExecutor = new ClickHouseExecutor(HostClient, Ch);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _container.DisposeAsync();
    }
}
