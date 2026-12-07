using Keel.Data.Postgres.Ddl;
using Keel.Data.Postgres.Migrations;
using Keel.Tooling;
using Keel.Tooling.Dev;

namespace Keel.Data.Tests.Tooling;

/// <summary><c>keel dev</c>: settings validation, flag parsing and the plan (pure; no process, database or Docker).</summary>
public sealed class DevPlanTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "keel-dev-" + Guid.NewGuid().ToString("N")[..8]);

    public DevPlanTests() => Directory.CreateDirectory(Path.Combine(_root, "host"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Host => Path.Combine(_root, "host");

    internal static readonly Dictionary<string, string?> Full = new()
    {
        ["Urls"] = "http://localhost:5090;http://0.0.0.0:5091",
        [KeelSettings.Keys.OwnerConnectionString] = "Host=localhost;Database=keel_x;Username=keel_owner",
        [KeelSettings.Keys.AdminConnectionString] = "Host=localhost;Database=keel_x;Username=postgres",
        [KeelSettings.Keys.ClickHouseEndpoint] = "http://localhost:58123",
        ["Keel:Auth:DevSigningKey"] = "k",
        ["Keel:Dev:Web:AppDir"] = "../web/app",
        ["Keel:Dev:Web:Url"] = "http://localhost:5174/",
        ["Keel:Dev:Docker:ComposeFile"] = "../deploy/compose.yml",
        ["Keel:Dev:Docker:Services:0"] = "postgres",
        ["Keel:Dev:Docker:Services:1"] = "clickhouse",
        ["Keel:Dev:Seed:Command"] = "keel demo seed",
        ["Keel:Dev:PersonasUrl"] = "http://localhost:5090/api/demo/personas",
        ["Keel:Dev:Links:0:Name"] = "Health",
        ["Keel:Dev:Links:0:Url"] = "http://localhost:5090/health",
    };

    private DevOptions Options(Dictionary<string, string?>? values = null) =>
        DevOptions.FromSettings(new KeelSettings(values ?? Full), Host);

    private static readonly DevModelState Clean = new(true, 0, 0);

    private static string Texts(IEnumerable<DevStep> steps) => string.Join('\n', steps.Select(s => $"{s.Kind}: {s.Text}"));

    [Fact]
    public void Options_ResolvePathsAgainstTheProjectDirectory_AndDefaults()
    {
        var o = Options();
        Assert.Equal("http://localhost:5090", o.ApiUrl); // the first of Urls
        Assert.Equal(Path.GetFullPath(Path.Combine(_root, "web", "app")), o.WebAppDirectory);
        Assert.Equal(Path.Combine(o.WebAppDirectory!, "src", "generated"), o.GeneratedDirectory);
        Assert.Equal("http://localhost:5174", o.WebUrl);
        Assert.Equal(["postgres", "clickhouse"], o.DockerServices);
        Assert.Equal(["keel", "demo", "seed"], o.SeedCommand);
        Assert.Equal(Path.Combine(Host, "db"), o.DatabaseDirectory);
        Assert.True(o.HasPostgres && o.HasPostgresAdmin && o.HasClickHouse && o.DevTokens);
        Assert.Equal("host", o.ProjectName); // no .csproj: the directory name

        var bare = DevOptions.FromSettings(new KeelSettings(_ => null), Host);
        Assert.Equal("http://localhost:5000", bare.ApiUrl);
        Assert.Null(bare.WebAppDirectory);
        Assert.Null(bare.GeneratedDirectory);
        Assert.Empty(bare.DockerServices);

        var commaList = new Dictionary<string, string?>(Full) { ["Keel:Dev:Docker:Services"] = "postgres, keycloak", ["Keel:Dev:Web:GeneratedDir"] = "gen" };
        Assert.Equal(["postgres", "keycloak"], Options(commaList).DockerServices);
        Assert.Equal(Path.Combine(Host, "gen"), Options(commaList).GeneratedDirectory);
    }

    [Fact]
    public void Options_ReportEveryProblemAtOnce()
    {
        var bad = new Dictionary<string, string?>
        {
            ["Keel:Dev:ApiUrl"] = "localhost:5090",
            ["Keel:Dev:Web:Script"] = "dev; rm -rf /",
            ["Keel:Dev:Docker:Services"] = "postgres,Bad Service",
            ["Keel:Dev:Seed:Command"] = "keel dev",
            ["Keel:Dev:HotReload"] = "maybe",
            ["Keel:Dev:Links:0:Name"] = "Only a name",
            ["Keel:Dev:Web:Url"] = "ftp://x",
        };
        var ex = Assert.Throws<DevConfigException>(() => Options(bad));
        Assert.Equal(8, ex.Errors.Count);
        Assert.Contains(ex.Errors, e => e.Contains("Keel:Dev:ApiUrl", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.Contains("'Bad Service' is not a compose service name", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.Contains("needs 'Keel:Dev:Docker:ComposeFile'", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.Contains("Seed:Command", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.Contains("HotReload", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.Contains("Links:0", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.Contains("Web:Url", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, e => e.Contains("Web:Script", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("--no-ui --seed --dry-run", true, false, true, true, false, null)]
    [InlineData("--no-watch --no-docker --auto-migrate add_orders", false, true, false, false, true, "add_orders")]
    [InlineData("", false, false, false, false, false, null)]
    public void Flags_Parse(string args, bool noUi, bool noWatch, bool seed, bool dryRun, bool noDocker, string? migration)
    {
        var flags = DevFlags.Parse(args.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(new DevFlags(noUi, noWatch, seed, dryRun, noDocker, migration), flags);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--seed --seed")]
    [InlineData("--auto-migrate")]
    [InlineData("--auto-migrate Bad-Name")]
    public void Flags_RejectUnknownDuplicateAndInvalid(string args) =>
        Assert.Throws<DevConfigException>(() => DevFlags.Parse(args.Split(' ')));

    [Fact]
    public void Plan_Full_RunsEverythingInOrder()
    {
        var steps = DevPlan.Build(Options(), new DevFlags(Seed: true), Clean);
        Assert.Equal("""
                     Docker: docker compose -f ../deploy/compose.yml up -d --wait postgres   (only when 'postgres' is not running)
                     Docker: docker compose -f ../deploy/compose.yml up -d --wait clickhouse   (only when 'clickhouse' is not running)
                     Keel: keel db ensure
                     Keel: keel bootstrap-roles
                     Keel: keel migrate apply
                     Keel: keel ch apply
                     Host: keel demo seed
                     Keel: keel emit ts ../web/app/src/generated
                     Start: api: dotnet watch --no-hot-reload   (in .)
                     Start: web: npm run dev   (in ../web/app)
                     """.ReplaceLineEndings("\n"), Texts(steps));
        var api = steps.Single(s => s.Name == "api").Command!;
        Assert.Equal(Host, api.WorkingDirectory);
        Assert.Equal(["emit", "ts", Path.Combine(_root, "web", "app", "src", "generated")], steps.Single(s => s.Text.StartsWith("keel emit", StringComparison.Ordinal)).Args);
    }

    [Fact]
    public void Plan_Flags_SkipDockerUiWatchAndSeed()
    {
        var text = Texts(DevPlan.Build(Options(), new DevFlags(NoUi: true, NoWatch: true, NoDocker: true), Clean));
        Assert.DoesNotContain("Docker:", text, StringComparison.Ordinal);
        Assert.Contains("Hint: --no-docker: compose services are not checked (postgres, clickhouse).", text, StringComparison.Ordinal);
        Assert.DoesNotContain("npm run", text, StringComparison.Ordinal);
        Assert.DoesNotContain("seed", text, StringComparison.Ordinal);
        Assert.Contains("Start: api: dotnet run   (in .)", text, StringComparison.Ordinal);
        Assert.Contains("keel emit ts", text, StringComparison.Ordinal); // clients stay current without the UI

        var hot = new Dictionary<string, string?>(Full) { ["Keel:Dev:HotReload"] = "true" };
        Assert.Contains("dotnet watch --non-interactive", Texts(DevPlan.Build(Options(hot), new DevFlags(), Clean)), StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_ModelChange_IsAHint_UnlessAutoMigrate()
    {
        var pending = new DevModelState(true, 3, 1);
        var hinted = DevPlan.Build(Options(), new DevFlags(), pending);
        var hint = Assert.Single(hinted, s => s.Kind == DevStepKind.Hint);
        Assert.Contains("3 statement(s), 1 destructive", hint.Text, StringComparison.Ordinal);
        Assert.Contains("keel migrate diff <name>", hint.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(hinted, s => s.Args is ["migrate", "diff", ..]); // never generated silently
        Assert.Contains(hinted, s => s.Args is ["migrate", "apply"]); // existing migrations still apply

        var auto = DevPlan.Build(Options(), new DevFlags(AutoMigrate: "add_orders"), pending);
        var diff = auto.Select((s, i) => (s, i)).Single(x => x.s.Args is ["migrate", "diff", "add_orders"]).i;
        var apply = auto.Select((s, i) => (s, i)).Single(x => x.s.Args is ["migrate", "apply"]).i;
        Assert.True(diff < apply);

        Assert.Contains(DevPlan.Build(Options(), new DevFlags(AutoMigrate: "x"), Clean), s => s.Text.Contains("nothing to generate", StringComparison.Ordinal));
        var fresh = DevPlan.Build(Options(), new DevFlags(), new DevModelState(false, 0, 0));
        Assert.Contains(fresh, s => s.Text.Contains("keel migrate diff initial --init", StringComparison.Ordinal));
        Assert.DoesNotContain(fresh, s => s.Args is ["migrate", "apply"]);
    }

    [Fact]
    public void Plan_Minimal_HostOnly_WithHints()
    {
        var text = Texts(DevPlan.Build(DevOptions.FromSettings(new KeelSettings(_ => null), Host), new DevFlags(Seed: true), Clean));
        Assert.Equal("""
                     Hint: 'ConnectionStrings:KeelOwner' is not set: the database is not migrated.
                     Hint: --seed: 'Keel:Dev:Seed:Command' is not set; nothing to seed.
                     Start: api: dotnet watch --no-hot-reload   (in .)
                     Hint: 'Keel:Dev:Web:AppDir' is not set: no UI dev server is started.
                     """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void Render_DryRun_PrintsTheNumberedPlanAndTheSummary()
    {
        var o = Options();
        var text = DevPlan.Render(DevPlan.Build(o, new DevFlags(DryRun: true), new DevModelState(true, 2, 0)), o, new DevFlags(DryRun: true), "dotnet Host.dll");
        Assert.StartsWith("keel dev plan for host (dry run: nothing is executed)\n   1. docker compose", text, StringComparison.Ordinal);
        Assert.Contains("     ! The model differs from db/snapshot.json: 2 statement(s).", text, StringComparison.Ordinal);
        Assert.Contains("After every rebuild: keel emit ts + keel migrate status", text, StringComparison.Ordinal);
        foreach (var line in new[]
                 {
                     "  API       http://localhost:5090", "  Model     http://localhost:5090/api/meta", "  UI        http://localhost:5174",
                     "  Health    http://localhost:5090/health", "  Personas  http://localhost:5090/api/demo/personas",
                     "  Tokens    dotnet Host.dll keel dev-token", "  OpenAPI   dotnet Host.dll keel emit openapi openapi.json",
                 })
            Assert.Contains(line, text, StringComparison.Ordinal);
        Assert.DoesNotContain("  UI        ", DevPlan.Render([], o, new DevFlags(NoUi: true), "x"), StringComparison.Ordinal);
    }

    [Fact]
    public void ModelState_ComparesTheModelWithTheSnapshot()
    {
        var db = Path.Combine(_root, "db");
        Assert.False(DevModelState.Inspect(Registry, db).HasHistory);
        Directory.CreateDirectory(db);
        File.WriteAllText(Path.Combine(db, MigrationFiles.SnapshotFile), PgSnapshotJson.Write(PgSnapshot.Empty));
        var pending = DevModelState.Inspect(Registry, db);
        Assert.True(pending.HasHistory && pending.Pending && pending.Statements > 0);
        File.WriteAllText(Path.Combine(db, MigrationFiles.SnapshotFile), PgSnapshotJson.Write(PgSchemaBuilder.Build(Registry)));
        Assert.Equal(new DevModelState(true, 0, 0), DevModelState.Inspect(Registry, db));
    }

    [Fact]
    public async Task MigrateStatus_IsReadOnly_AndNamesPendingStatements()
    {
        var db = Path.Combine(_root, "db");
        var settings = new KeelSettings(new Dictionary<string, string?> { [KeelSettings.Keys.DatabaseDirectory] = db });
        var output = new StringWriter();
        Assert.Equal(1, await KeelCommands.RunAsync(["keel", "migrate", "status"], Registry, settings, output));
        Assert.Contains("No migration history", output.ToString(), StringComparison.Ordinal);

        Directory.CreateDirectory(db);
        File.WriteAllText(Path.Combine(db, MigrationFiles.SnapshotFile), PgSnapshotJson.Write(PgSnapshot.Empty));
        output = new StringWriter();
        Assert.Equal(0, await KeelCommands.RunAsync(["keel", "migrate", "status"], Registry, settings, output));
        Assert.Contains("The model differs from", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE", output.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(db, MigrationFiles.MigrationsFolder))); // nothing written

        var chosen = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") is { Length: > 0 } || Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") is { Length: > 0 };
        Assert.Equal(chosen ? null : "Development", KeelCommands.DevEnvironmentName(["keel", "dev", "--dry-run"])); // unless chosen explicitly
        Assert.Null(KeelCommands.DevEnvironmentName(["keel", "migrate", "apply"]));
    }

    [Fact]
    public async Task DevAndDoctor_RejectBadFlagsAndSettings_WithExitCode1()
    {
        var output = new StringWriter();
        Assert.Equal(1, await KeelCommands.RunAsync(["keel", "dev", "--bogus"], Registry, new KeelSettings(_ => null), output));
        Assert.Contains("Unknown option: --bogus", output.ToString(), StringComparison.Ordinal);
        output = new StringWriter();
        Assert.Equal(1, await KeelCommands.RunAsync(["keel", "doctor"], Registry,
            new KeelSettings(new Dictionary<string, string?> { ["Keel:Dev:Docker:Services"] = "postgres" }), output));
        Assert.Contains("needs 'Keel:Dev:Docker:ComposeFile'", output.ToString(), StringComparison.Ordinal);
    }
}
