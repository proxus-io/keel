using System.Text.RegularExpressions;

namespace Keel.Tooling.Dev;

/// <summary>A named URL printed in the <c>keel dev</c> summary (<c>Keel:Dev:Links:{i}:Name</c> / <c>:Url</c>).</summary>
public sealed record DevLink(string Name, string Url);

/// <summary>
/// The <c>Keel:Dev</c> section, validated at the boundary (every problem is reported at once). Relative paths are relative to the working
/// directory, which must be the host project directory (as for <c>keel migrate</c>):
/// <list type="bullet">
/// <item><c>Keel:Dev:ApiUrl</c> — the host's URL (default: the first of <c>Urls</c>, else <c>http://localhost:5000</c>).</item>
/// <item><c>Keel:Dev:Web:AppDir</c> — the Vite app started with <c>npm run &lt;Script&gt;</c> (<c>Keel:Dev:Web:Script</c>, default <c>dev</c>);
/// <c>Keel:Dev:Web:GeneratedDir</c> — where <c>keel emit ts</c> writes (default <c>&lt;AppDir&gt;/src/generated</c>);
/// <c>Keel:Dev:Web:Url</c> — the UI URL for the summary.</item>
/// <item><c>Keel:Dev:Docker:ComposeFile</c> + <c>Keel:Dev:Docker:Services</c> (array or comma list) — services started with
/// <c>docker compose up -d --wait</c> when they are not running (running containers are never recreated).</item>
/// <item><c>Keel:Dev:Seed:Command</c> — the host's seed command for <c>--seed</c> (e.g. <c>keel demo seed</c>).</item>
/// <item><c>Keel:Dev:HotReload</c> (false) — <c>dotnet watch</c> with hot reload instead of rebuild + restart on every change.</item>
/// <item><c>Keel:Dev:PersonasUrl</c>, <c>Keel:Dev:Links</c> — extra summary lines.</item>
/// </list>
/// </summary>
public sealed partial record DevOptions
{
    public const string Prefix = "Keel:Dev:";
    private const int MaxLinks = 20;

    public required string ProjectDirectory { get; init; }
    public required string ProjectName { get; init; }
    public required string ApiUrl { get; init; }
    public required string DatabaseDirectory { get; init; }
    public bool HasPostgres { get; init; }
    public bool HasPostgresAdmin { get; init; }
    public bool HasClickHouse { get; init; }
    public string? WebAppDirectory { get; init; }
    public string? GeneratedDirectory { get; init; }
    public string WebScript { get; init; } = "dev";
    public string? WebUrl { get; init; }
    public string? ComposeFile { get; init; }
    public IReadOnlyList<string> DockerServices { get; init; } = [];
    /// <summary>The seed command's arguments, starting with <c>keel</c>.</summary>
    public IReadOnlyList<string>? SeedCommand { get; init; }
    public bool HotReload { get; init; }
    public bool DevTokens { get; init; }
    public string? PersonasUrl { get; init; }
    public IReadOnlyList<DevLink> Links { get; init; } = [];

    /// <summary>Reads and validates the settings; throws <see cref="DevConfigException"/> listing every problem.</summary>
    public static DevOptions FromSettings(IKeelSettings settings, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = new List<string>();
        var root = Path.GetFullPath(workingDirectory);
        string? Get(string key) => settings[key] is { Length: > 0 } v ? v.Trim() : null;
        string? PathOf(string key) => Get(key) is { } p ? Path.GetFullPath(Path.Combine(root, p)) : null;
        string? UrlOf(string key, string? value)
        {
            if (value is null) return null;
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") return value.TrimEnd('/');
            errors.Add($"'{key}' must be an absolute http(s) URL (got '{value}').");
            return null;
        }

        var urls = Get("Urls")?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        var apiKey = Get(Prefix + "ApiUrl") is null ? "Urls" : Prefix + "ApiUrl";
        var api = UrlOf(apiKey, Get(Prefix + "ApiUrl") ?? urls) ?? "http://localhost:5000";

        var appDir = PathOf(Prefix + "Web:AppDir");
        var generated = PathOf(Prefix + "Web:GeneratedDir") ?? (appDir is null ? null : Path.Combine(appDir, "src", "generated"));
        var script = Get(Prefix + "Web:Script") ?? "dev";
        if (!ScriptName().IsMatch(script)) errors.Add($"'{Prefix}Web:Script' must be an npm script name (got '{script}').");

        var services = List(settings, Prefix + "Docker:Services");
        foreach (var s in services.Where(s => !ServiceName().IsMatch(s)))
            errors.Add($"'{Prefix}Docker:Services': '{s}' is not a compose service name.");
        var compose = PathOf(Prefix + "Docker:ComposeFile");
        if (services.Count > 0 && compose is null) errors.Add($"'{Prefix}Docker:Services' needs '{Prefix}Docker:ComposeFile'.");

        IReadOnlyList<string>? seed = null;
        if (Get(Prefix + "Seed:Command") is { } seedText)
        {
            var parts = seedText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts is not ["keel", _, ..] || parts[1] is "dev" or "doctor")
                errors.Add($"'{Prefix}Seed:Command' must be a keel command of the host, e.g. 'keel demo seed' (got '{seedText}').");
            else seed = parts;
        }

        var hotReload = false;
        if (Get(Prefix + "HotReload") is { } hr && !bool.TryParse(hr, out hotReload))
            errors.Add($"'{Prefix}HotReload' must be true or false (got '{hr}').");

        var links = new List<DevLink>();
        for (var i = 0; i < MaxLinks; i++)
        {
            var name = Get($"{Prefix}Links:{i}:Name");
            var url = Get($"{Prefix}Links:{i}:Url");
            if (name is null && url is null) break;
            if (name is null || url is null) errors.Add($"'{Prefix}Links:{i}' needs both Name and Url.");
            else if (UrlOf($"{Prefix}Links:{i}:Url", url) is { } u) links.Add(new DevLink(name, u));
        }

        var webUrl = UrlOf(Prefix + "Web:Url", Get(Prefix + "Web:Url"));
        var personas = UrlOf(Prefix + "PersonasUrl", Get(Prefix + "PersonasUrl"));
        if (errors.Count > 0) throw new DevConfigException(errors);

        var project = Directory.Exists(root) ? Directory.GetFiles(root, "*.csproj").Order(StringComparer.Ordinal).FirstOrDefault() : null;
        return new DevOptions
        {
            ProjectDirectory = root,
            ProjectName = project is null ? Path.GetFileName(root) : Path.GetFileNameWithoutExtension(project),
            ApiUrl = api,
            DatabaseDirectory = PathOf(KeelSettings.Keys.DatabaseDirectory) ?? Path.Combine(root, "db"),
            HasPostgres = Get(KeelSettings.Keys.OwnerConnectionString) is not null,
            HasPostgresAdmin = Get(KeelSettings.Keys.AdminConnectionString) is not null,
            HasClickHouse = Get(KeelSettings.Keys.ClickHouseEndpoint) is not null,
            WebAppDirectory = appDir,
            GeneratedDirectory = generated,
            WebScript = script,
            WebUrl = webUrl,
            ComposeFile = compose,
            DockerServices = services,
            SeedCommand = seed,
            HotReload = hotReload,
            DevTokens = Get("Keel:Auth:DevSigningKey") is not null,
            PersonasUrl = personas,
            Links = links,
        };
    }

    /// <summary>A list setting: a JSON array (<c>key:0</c>, <c>key:1</c>, ...) or one comma-separated value.</summary>
    private static List<string> List(IKeelSettings settings, string key)
    {
        if (settings[key] is { Length: > 0 } text) return [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        var list = new List<string>();
        for (var i = 0; i < 50 && settings[$"{key}:{i}"] is { Length: > 0 } item; i++) list.Add(item.Trim());
        return list;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9:_.-]{0,63}$")]
    private static partial Regex ScriptName();

    [GeneratedRegex("^[a-z0-9][a-z0-9_.-]{0,63}$")]
    private static partial Regex ServiceName();
}

/// <summary>Invalid <c>Keel:Dev</c> settings or <c>keel dev</c> arguments.</summary>
public sealed class DevConfigException(IReadOnlyList<string> errors)
    : Exception("Invalid keel dev configuration:\n  " + string.Join("\n  ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;

    public DevConfigException(string error) : this([error]) { }
}

/// <summary>The flags of <c>keel dev</c> / <c>keel doctor</c>.</summary>
public sealed partial record DevFlags(bool NoUi = false, bool NoWatch = false, bool Seed = false, bool DryRun = false, bool NoDocker = false,
    string? AutoMigrate = null)
{
    public const string Usage = "[--no-ui] [--no-watch] [--no-docker] [--seed] [--auto-migrate <name>] [--dry-run]";

    public static DevFlags Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var flags = new DevFlags();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (!seen.Add(a)) throw new DevConfigException($"Duplicate option: {a}");
            flags = a switch
            {
                "--no-ui" => flags with { NoUi = true },
                "--no-watch" => flags with { NoWatch = true },
                "--seed" => flags with { Seed = true },
                "--dry-run" => flags with { DryRun = true },
                "--no-docker" => flags with { NoDocker = true },
                "--auto-migrate" when i + 1 < args.Count && MigrationName().IsMatch(args[i + 1]) => flags with { AutoMigrate = args[++i] },
                "--auto-migrate" => throw new DevConfigException(
                    "--auto-migrate needs a migration name (lower-case letters, digits and underscores, max 100)."),
                _ => throw new DevConfigException($"Unknown option: {a}. Usage: keel dev {Usage}"),
            };
        }
        return flags;
    }

    [GeneratedRegex("^[a-z0-9_]{1,100}$")]
    private static partial Regex MigrationName();
}
