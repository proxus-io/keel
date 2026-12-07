using Keel.Data.Postgres.Ddl;
using Keel.Data.Postgres.Migrations;
using Keel.Metadata;

namespace Keel.Tooling.Dev;

/// <summary>The model compared with the migration history (<c>db/snapshot.json</c>); file-only, no database.</summary>
public sealed record DevModelState(bool HasHistory, int Statements, int Destructive)
{
    public bool Pending => Statements + Destructive > 0;

    public static DevModelState Inspect(ModelRegistry registry, string databaseDirectory)
    {
        if (!File.Exists(Path.Combine(databaseDirectory, MigrationFiles.SnapshotFile))) return new(false, 0, 0);
        var plan = MigrationDiffer.Diff(MigrationFiles.ReadSnapshot(databaseDirectory), PgSchemaBuilder.Build(registry));
        return new(true, plan.Statements.Count, plan.Destructive.Count);
    }

    public string Describe(string databaseDirectory) =>
        $"The model differs from {Path.Combine(databaseDirectory, MigrationFiles.SnapshotFile)}: {Statements} statement(s)" +
        (Destructive > 0 ? $", {Destructive} destructive" : "") + ".";
}

public enum DevStepKind
{
    /// <summary><c>docker compose up -d --wait &lt;service&gt;</c> when the service is not running.</summary>
    Docker,
    /// <summary>A keel command run in-process (<c>migrate apply</c>, <c>ch apply</c>, <c>emit ts</c>, ...).</summary>
    Keel,
    /// <summary>A host command run as a child of the host (the seed command).</summary>
    Host,
    /// <summary>Nothing to run: a hint for the developer.</summary>
    Hint,
    /// <summary>A long-running process (host under <c>dotnet watch</c>, Vite).</summary>
    Start,
}

/// <summary>One step of the plan. <see cref="Args"/>: the keel/host arguments, the compose service, or (Start) the command.</summary>
public sealed record DevStep(DevStepKind Kind, string Text, IReadOnlyList<string> Args, DevCommand? Command = null, string? Name = null);

/// <summary>
/// Builds the <c>keel dev</c> plan from the validated settings, the flags and the model state — a pure function (the dry run prints it,
/// the runner executes it): compose services → database (+ roles) → model check (a hint, or <c>--auto-migrate</c>) → migrations →
/// ClickHouse → seed → TypeScript clients → host (<c>dotnet watch</c>) and UI (<c>npm run dev</c>).
/// </summary>
public static class DevPlan
{
    public static IReadOnlyList<DevStep> Build(DevOptions options, DevFlags flags, DevModelState model, string dotnet = "dotnet",
        string npm = "npm")
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(flags);
        ArgumentNullException.ThrowIfNull(model);
        var steps = new List<DevStep>();
        string Rel(string path) => Path.GetRelativePath(options.ProjectDirectory, path);
        void Keel(params string[] args) => steps.Add(new(DevStepKind.Keel,
            "keel " + string.Join(' ', args.Select(a => DevCommand.Quote(Path.IsPathRooted(a) ? Rel(a) : a))), args));
        void Hint(string text) => steps.Add(new(DevStepKind.Hint, text, []));

        if (options.DockerServices.Count > 0)
        {
            if (flags.NoDocker) Hint("--no-docker: compose services are not checked (" + string.Join(", ", options.DockerServices) + ").");
            else
                foreach (var service in options.DockerServices)
                    steps.Add(new(DevStepKind.Docker,
                        $"docker compose -f {DevCommand.Quote(Rel(options.ComposeFile!))} up -d --wait {service}   (only when '{service}' is not running)",
                        [service]));
        }

        if (options.HasPostgres && options.HasPostgresAdmin)
        {
            Keel("db", "ensure");
            Keel("bootstrap-roles");
        }

        if (!model.HasHistory)
            Hint($"No migration history in {Rel(options.DatabaseDirectory)}: start one with `keel migrate diff initial --init`.");
        else if (model.Pending && flags.AutoMigrate is { } name)
        {
            Hint(model.Describe(Rel(options.DatabaseDirectory)) + $" --auto-migrate: generating migration '{name}' (review it before committing).");
            Keel("migrate", "diff", name);
        }
        else if (model.Pending)
            Hint(model.Describe(Rel(options.DatabaseDirectory)) +
                 " Review the change and run `keel migrate diff <name>` (or `keel dev --auto-migrate <name>`); no migration is generated silently.");
        else if (flags.AutoMigrate is not null)
            Hint("--auto-migrate: the model matches the snapshot; nothing to generate.");

        if (model.HasHistory && options.HasPostgres) Keel("migrate", "apply");
        else if (!options.HasPostgres) Hint($"'{KeelSettings.Keys.OwnerConnectionString}' is not set: the database is not migrated.");
        if (options.HasClickHouse) Keel("ch", "apply");

        if (flags.Seed)
        {
            if (options.SeedCommand is { } seed) steps.Add(new(DevStepKind.Host, string.Join(' ', seed), [.. seed]));
            else Hint($"--seed: '{DevOptions.Prefix}Seed:Command' is not set; nothing to seed.");
        }

        if (options.GeneratedDirectory is { } generated) Keel("emit", "ts", generated);

        var hostArgs = flags.NoWatch ? new[] { "run" }
            : options.HotReload ? ["watch", "--non-interactive"] : ["watch", "--no-hot-reload"];
        var host = new DevCommand(dotnet, hostArgs, options.ProjectDirectory,
            new Dictionary<string, string> { ["DOTNET_WATCH_SUPPRESS_EMOJIS"] = "1" });
        steps.Add(new(DevStepKind.Start, $"api: {host.Display}   (in .)", [], host, "api"));
        if (!flags.NoUi && options.WebAppDirectory is { } app)
        {
            var web = new DevCommand(npm, ["run", options.WebScript], app);
            steps.Add(new(DevStepKind.Start, $"web: {web.Display}   (in {Rel(app)})", [], web, "web"));
        }
        else if (!flags.NoUi) Hint($"'{DevOptions.Prefix}Web:AppDir' is not set: no UI dev server is started.");
        return steps;
    }

    /// <summary>The plan as numbered lines plus the summary (the <c>--dry-run</c> output).</summary>
    public static string Render(IReadOnlyList<DevStep> steps, DevOptions options, DevFlags flags, string self)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var lines = new List<string> { $"keel dev plan for {options.ProjectName} (dry run: nothing is executed)" };
        var n = 0;
        foreach (var step in steps)
            lines.Add(step.Kind == DevStepKind.Hint ? "     ! " + step.Text : $"  {++n,2}. {step.Text}");
        if (!flags.NoWatch && options.GeneratedDirectory is not null)
            lines.Add("     After every rebuild: keel emit ts + keel migrate status (re-run by the dev loop).");
        lines.Add("");
        lines.AddRange(Summary(options, flags, self));
        return string.Join('\n', lines);
    }

    /// <summary>URLs and hints printed once the dev loop runs.</summary>
    public static IReadOnlyList<string> Summary(DevOptions options, DevFlags flags, string self)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(flags);
        var lines = new List<string>
        {
            $"  API       {options.ApiUrl}",
            $"  Model     {options.ApiUrl}/api/meta",
            $"  OpenAPI   {self} keel emit openapi openapi.json",
        };
        if (!flags.NoUi && options.WebAppDirectory is not null && options.WebUrl is { } ui) lines.Add($"  UI        {ui}");
        foreach (var link in options.Links) lines.Add($"  {link.Name,-9} {link.Url}");
        if (options.PersonasUrl is { } personas) lines.Add($"  Personas  {personas}");
        if (options.DevTokens)
            lines.Add($"  Tokens    {self} keel dev-token --user <guid> --tenant <guid> --roles A,B   (Keel:Auth:DevSigningKey is set)");
        lines.Add("  Stop      Ctrl+C (stops the host and the UI)");
        return lines;
    }
}
