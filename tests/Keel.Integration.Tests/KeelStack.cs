using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using Keel.AspNetCore;
using Keel.AspNetCore.Auth;
using Keel.Data.Postgres.Ddl;
using Keel.Generated;
using Keel.Metadata;
using Keel.Runtime.Security;
using Keel.Tooling;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.ClickHouse;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Keel.Integration.Tests.KeelStack))]

namespace Keel.Integration.Tests;

/// <summary>
/// The real Sample.Host (<see cref="WebApplicationFactory{TEntryPoint}"/>) on postgres:18 + clickhouse:26.8, prepared like
/// production: <c>keel bootstrap-roles</c>, <c>keel migrate diff/apply</c> (keel_owner), <c>keel ch apply</c>, then the demo
/// data of both tenants via the host's own <c>keel seed</c> command (a child process of the built Sample.Host). The API runs as
/// keel_app (RLS enforced) with development tokens; the OIDC authority points nowhere (hermetic).
/// <para>Seeded tenants are read-only for the suite (only writes that must fail touch them); tests that need successful
/// writes use a fresh <see cref="Tenant"/>.</para>
/// </summary>
public sealed class KeelStack : IAsyncLifetime
{
    public const string SigningKey = "keel-integration-signing-key-0123456789";
    public const string Audience = "keel-api";
    /// <summary>HMAC key of view-as tokens (<c>Keel:Security:ViewAsKey</c>, UTF-8).</summary>
    public const string ViewAsKey = "keel-integration-view-as-key-0123456789";
    /// <summary>The host's restricted ClickHouse user (row policies per tenant, see ClickHouseTenantPolicy).</summary>
    public const string HostChUser = "keel_host", HostChPassword = "keel-host-pw";
    public const int ExportMaxRows = 25;
    /// <summary>The system operator role of the test host (<c>Keel:Users:OperatorRole</c>; token only).</summary>
    public const string OperatorRole = "keel-operator";
    private const string OwnerPassword = "owner-pw", AppPassword = "app-pw", ClickHousePassword = "keel-pw";

    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:18").WithDatabase("keel")
        .WithUsername("postgres").WithPassword("postgres").Build();
    private readonly ClickHouseContainer _ch = new ClickHouseBuilder("clickhouse/clickhouse-server:26.8")
        .WithUsername("keel").WithPassword(ClickHousePassword).WithEnvironment("CLICKHOUSE_DEFAULT_ACCESS_MANAGEMENT", "1").Build();

    public static readonly ModelRegistry Registry = new(KeelModules.All);

    /// <summary>The same role set as the test host: module roles + <see cref="TestRoles.All"/>.</summary>
    public static readonly SecurityEngine Security = new(Registry, [.. KeelModules.All.SelectMany(m => m.Roles), .. TestRoles.All]);

    public KeelAuthOptions Auth { get; } = new() { DevSigningKey = SigningKey, Audience = Audience };
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public string AppConnectionString { get; private set; } = "";
    public string AdminConnectionString { get; private set; } = "";
    /// <summary>The blob directory of the test host (<c>Keel:Files:Root</c>).</summary>
    public string FilesRoot { get; } = Path.Combine(AppContext.BaseDirectory, "scratch", "files-" + Guid.NewGuid().ToString("N")[..8]);

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_pg.StartAsync(), _ch.StartAsync());
        AdminConnectionString = _pg.GetConnectionString();
        string As(string user, string password) =>
            new NpgsqlConnectionStringBuilder(AdminConnectionString) { Username = user, Password = password }.ConnectionString;
        AppConnectionString = As(PostgresDdl.AppRole, AppPassword);
        var chEndpoint = new UriBuilder("http", _ch.Hostname, _ch.GetMappedPublicPort(ClickHouseBuilder.HttpPort)).Uri.ToString();
        ClickHouseEndpoint = chEndpoint;
        var scratch = Path.Combine(AppContext.BaseDirectory, "scratch", "it-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        var settings = new Dictionary<string, string?>
        {
            [KeelSettings.Keys.AdminConnectionString] = AdminConnectionString,
            [KeelSettings.Keys.OwnerConnectionString] = As(PostgresDdl.OwnerRole, OwnerPassword),
            [KeelSettings.Keys.OwnerPassword] = OwnerPassword,
            [KeelSettings.Keys.AppPassword] = AppPassword,
            [KeelSettings.Keys.DatabaseDirectory] = Path.Combine(scratch, "db"),
            [KeelSettings.Keys.ClickHouseEndpoint] = chEndpoint,
            [KeelSettings.Keys.ClickHouseAdminUser] = "keel",
            [KeelSettings.Keys.ClickHouseAdminPassword] = ClickHousePassword,
            [KeelSettings.Keys.ClickHouseUser] = HostChUser, // created by `keel ch apply`: telemetry only, tenant row policies
            [KeelSettings.Keys.ClickHousePassword] = HostChPassword,
        };
        var output = new StringWriter();
        foreach (var command in new[] { "keel bootstrap-roles", "keel migrate diff init --init", "keel migrate apply", "keel ch apply" })
            Assert.True(await KeelCommands.RunAsync(command.Split(' '), Registry, new KeelSettings(settings), output) == 0, output.ToString());

        await SeedAsync(scratch, chEndpoint);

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
            ["Keel:Query:CursorKey"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("keel-integration-cursor-key-0123456789")),
            // Small enough for the row-limit tests (seeded tenants have 40 products), large enough for the fresh-tenant exports.
            // The differential tests compare SQL with the code point evaluator; SortOrderTests switch users to "locale".
            ["Keel:Settings:Defaults:ui.sortOrder"] = "codepoint",
            ["Keel:Export:MaxRows"] = ExportMaxRows.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Keel:Files:Root"] = FilesRoot,
            ["Keel:Security:ViewAsKey"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(ViewAsKey)),
            ["Keel:Users:RoleSource"] = "union",
            ["Keel:Users:OperatorRole"] = OperatorRole,
        };
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(app));
            // Same options as the host (configuration + KeelModules.All), plus the test roles.
            b.ConfigureTestServices(services => services.AddSingleton(sp =>
            {
                var options = KeelOptions.FromConfiguration(sp.GetRequiredService<IConfiguration>());
                options.Modules = KeelModules.All;
                foreach (var role in TestRoles.All) options.AdditionalRoles.Add(role);
                return options;
            }));
        });
        // Build the host now: WebApplicationFactory creates it lazily and not thread-safely, so test classes that touch it first in
        // parallel could each get their own host (two runtimes, two live hubs).
        _ = Factory.Server;
    }

    /// <summary>Runs <c>Sample.Host keel seed</c> (the real command) against the containers.</summary>
    private async Task SeedAsync(string workingDirectory, string chEndpoint)
    {
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h && File.Exists(h) ? h : "dotnet";
        var start = new ProcessStartInfo(host)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in new[] { Path.Combine(AppContext.BaseDirectory, "Sample.Host.dll"), "keel", "seed" }) start.ArgumentList.Add(arg);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Testing";
        start.Environment["DOTNET_ENVIRONMENT"] = "Testing";
        start.Environment["ConnectionStrings__KeelApp"] = AppConnectionString;
        start.Environment["Keel__ClickHouse__Endpoint"] = chEndpoint;
        start.Environment["Keel__ClickHouse__User"] = HostChUser;
        start.Environment["Keel__ClickHouse__Password"] = HostChPassword;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Sample.Host.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await process.WaitForExitAsync(timeout.Token);
        Assert.True(process.ExitCode == 0, $"keel seed failed ({process.ExitCode}):\n{await stdout}\n{await stderr}");
    }

    /// <summary>A client authenticated as (user, tenant, roles) with a development token.</summary>
    public HttpClient Client(Guid user, Guid tenant, params string[] roles)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KeelDevTokens.Create(Auth, user, tenant, roles));
        return client;
    }

    public HttpClient Anonymous() => Factory.CreateClient();

    /// <summary>The ClickHouse HTTP endpoint of the stack.</summary>
    public string ClickHouseEndpoint { get; private set; } = "";

    /// <summary>A ClickHouse client as the admin user (no row policies; mutations allowed).</summary>
    public Keel.Data.ClickHouse.ClickHouseClient ClickHouseAdmin() => new(new HttpClient(),
        new Keel.Data.ClickHouse.ClickHouseOptions { Endpoint = new Uri(ClickHouseEndpoint), User = "keel", Password = ClickHousePassword });

    /// <summary>First column of the first row of <paramref name="sql"/> as the superuser (RLS bypassed), as text ("" for NULL).</summary>
    public async Task<string> AdminScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(AdminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    // Seeded users (deploy/keycloak realm ids) in their tenants.
    public HttpClient Admin => Client(DemoTenants.Admin, DemoTenants.TenantA, SampleRoles.Administrator);
    public HttpClient Alice => Client(DemoTenants.Alice, DemoTenants.TenantA, SampleRoles.Sales);
    public HttpClient Bob => Client(DemoTenants.Bob, DemoTenants.TenantB, SampleRoles.Manager);
    public HttpClient Victor => Client(DemoTenants.Victor, DemoTenants.TenantA, SampleRoles.Viewer);
    public HttpClient Tina => Client(DemoTenants.Tina, DemoTenants.TenantA, SampleRoles.TelemetryOperator);
    public HttpClient AdminB => Client(Guid.CreateVersion7(), DemoTenants.TenantB, SampleRoles.Administrator);

    public async ValueTask DisposeAsync()
    {
        if (Factory is not null) await Factory.DisposeAsync();
        await Task.WhenAll(_pg.DisposeAsync().AsTask(), _ch.DisposeAsync().AsTask());
    }
}
