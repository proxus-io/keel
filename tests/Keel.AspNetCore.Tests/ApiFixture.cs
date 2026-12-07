using System.Net.Http.Headers;
using System.Text;
using Keel.AspNetCore;
using Keel.AspNetCore.Auth;
using Keel.Data.Postgres.Ddl;
using Keel.Generated;
using Keel.Metadata;
using Keel.Tooling;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Testcontainers.ClickHouse;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Keel.AspNetCore.Tests.ApiFixture))]

namespace Keel.AspNetCore.Tests;

/// <summary>
/// The real Sample.Host (<see cref="WebApplicationFactory{TEntryPoint}"/>) on postgres:18 + clickhouse:26.8 prepared exactly like
/// production: <c>keel bootstrap-roles</c>, <c>keel migrate diff/apply</c> (as keel_owner), <c>keel ch apply</c>; the API connects as
/// keel_app (RLS enforced). Authentication uses development tokens; the OIDC authority points nowhere (hermetic).
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    public const string SigningKey = "keel-tests-signing-key-0123456789abcdef";
    public const string Audience = "keel-api";
    /// <summary>HMAC key of view-as tokens (<c>Keel:Security:ViewAsKey</c>, UTF-8).</summary>
    public const string ViewAsKey = "keel-tests-view-as-key-0123456789abcdef";
    /// <summary>The host's restricted ClickHouse user (row policies per tenant, see ClickHouseTenantPolicy).</summary>
    public const string HostChUser = "keel_host", HostChPassword = "keel-host-pw";
    private const string OwnerPassword = "owner-pw", AppPassword = "app-pw", DispatcherPassword = "dispatcher-pw";

    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:18").WithDatabase("keel")
        .WithUsername("postgres").WithPassword("postgres").Build();
    private readonly ClickHouseContainer _ch = new ClickHouseBuilder("clickhouse/clickhouse-server:26.8")
        .WithUsername("keel").WithPassword("keel-pw").WithEnvironment("CLICKHOUSE_DEFAULT_ACCESS_MANAGEMENT", "1").Build();

    public static readonly ModelRegistry Registry = new(KeelModules.All);
    public KeelAuthOptions Auth { get; } = new() { DevSigningKey = SigningKey, Audience = Audience };
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public string AppConnectionString { get; private set; } = "";
    public string AdminConnectionString { get; private set; } = "";
    /// <summary>The outbox dispatcher role (not configured in <see cref="Factory"/>: its dispatcher stays disabled).</summary>
    public string DispatcherConnectionString { get; private set; } = "";
    /// <summary>The host configuration of <see cref="Factory"/> (tests derive variants from it).</summary>
    public IReadOnlyDictionary<string, string?> AppSettings { get; private set; } = new Dictionary<string, string?>();
    /// <summary>The blob directory of <see cref="Factory"/> (<c>Keel:Files:Root</c>).</summary>
    public string FilesRoot { get; } = Path.Combine(AppContext.BaseDirectory, "scratch", "files-" + Guid.NewGuid().ToString("N")[..8]);

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_pg.StartAsync(), _ch.StartAsync());
        var admin = AdminConnectionString = _pg.GetConnectionString();
        string As(string user, string password) =>
            new NpgsqlConnectionStringBuilder(admin) { Username = user, Password = password }.ConnectionString;
        AppConnectionString = As(PostgresDdl.AppRole, AppPassword);
        DispatcherConnectionString = As(PostgresDdl.DispatcherRole, DispatcherPassword);
        var chEndpoint = new UriBuilder("http", _ch.Hostname, _ch.GetMappedPublicPort(ClickHouseBuilder.HttpPort)).Uri.ToString();
        var dbDirectory = Path.Combine(AppContext.BaseDirectory, "scratch", "db-" + Guid.NewGuid().ToString("N")[..8]);
        var settings = new Dictionary<string, string?>
        {
            [KeelSettings.Keys.AdminConnectionString] = admin,
            [KeelSettings.Keys.OwnerConnectionString] = As(PostgresDdl.OwnerRole, OwnerPassword),
            [KeelSettings.Keys.OwnerPassword] = OwnerPassword,
            [KeelSettings.Keys.AppPassword] = AppPassword,
            [KeelSettings.Keys.DispatcherPassword] = DispatcherPassword,
            [KeelSettings.Keys.DatabaseDirectory] = dbDirectory,
            [KeelSettings.Keys.ClickHouseEndpoint] = chEndpoint,
            [KeelSettings.Keys.ClickHouseAdminUser] = "keel",
            [KeelSettings.Keys.ClickHouseAdminPassword] = "keel-pw",
            [KeelSettings.Keys.ClickHouseUser] = HostChUser, // created by `keel ch apply`: telemetry only, tenant row policies
            [KeelSettings.Keys.ClickHousePassword] = HostChPassword,
        };
        var output = new StringWriter();
        foreach (var command in new[] { "keel bootstrap-roles", "keel migrate diff init --init", "keel migrate apply", "keel ch apply" })
            Assert.True(await KeelCommands.RunAsync(command.Split(' '), Registry, new KeelSettings(settings), output) == 0, output.ToString());

        var app = new Dictionary<string, string?>
        {
            [KeelOptions.AppConnectionStringKey] = AppConnectionString,
            ["Keel:ClickHouse:Endpoint"] = chEndpoint,
            ["Keel:ClickHouse:User"] = HostChUser,
            ["Keel:ClickHouse:Password"] = HostChPassword,
            ["Keel:Auth:Authority"] = "http://127.0.0.1:9/realms/none",
            ["Keel:Auth:RequireHttpsMetadata"] = "false",
            ["Keel:Auth:Audience"] = Audience,
            ["Keel:Auth:DevSigningKey"] = SigningKey,
            ["Keel:Auth:AllowDevTokens"] = "true", // the "Testing" environment needs the explicit opt-in
            ["Keel:Query:CursorKey"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("keel-tests-cursor-key-0123456789abcdef")),
            ["Keel:Files:Root"] = FilesRoot,
            ["Keel:Security:ViewAsKey"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(ViewAsKey)),
        };
        AppSettings = app;
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(app));
        });
        // Start the host now: WebApplicationFactory starts it lazily and not thread-safely, so parallel first CreateClient calls
        // could start two hosts (two LiveHubs: LiveTests' per-user limit then counted on different nodes).
        _ = Factory.Server;
    }

    /// <summary>A client authenticated as (user, tenant, roles) with a development token.</summary>
    public HttpClient Client(Guid user, Guid tenant, params string[] roles)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KeelDevTokens.Create(Auth, user, tenant, roles));
        return client;
    }

    public HttpClient Anonymous() => Factory.CreateClient();

    public async ValueTask DisposeAsync()
    {
        if (Factory is not null) await Factory.DisposeAsync();
        await Task.WhenAll(_pg.DisposeAsync().AsTask(), _ch.DisposeAsync().AsTask());
    }
}
