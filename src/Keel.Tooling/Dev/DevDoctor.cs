using System.Globalization;
using System.Net.NetworkInformation;

namespace Keel.Tooling.Dev;

public enum DevCheckStatus { Ok, Skipped, Warning, Error }

/// <summary>One prerequisite check: what was checked, the outcome and (for warnings and errors) what to do about it.</summary>
public sealed record DevCheck(string Name, DevCheckStatus Status, string Detail, string? Fix = null);

/// <summary>
/// The read-only prerequisite checks of <c>keel doctor</c> (and of <c>keel dev</c> before it changes anything): .NET SDK, host project,
/// Node.js/npm and the web app (when the UI is started), Docker and the compose file (when services are configured), database settings,
/// migration history and model state, and the ports. Nothing is started, created or connected to.
/// </summary>
public sealed class DevDoctor(IDevProcessRunner runner, Func<int, bool>? portInUse = null)
{
    /// <summary>The minimum Node.js version (the web workspace's <c>engines.node</c>).</summary>
    public static readonly Version MinimumNode = new(22, 12);

    public const string ApiPort = "API port", UiPort = "UI port";

    private readonly Func<int, bool> _portInUse = portInUse ?? IsListening;

    public async Task<IReadOnlyList<DevCheck>> CheckAsync(DevOptions options, DevFlags flags, DevModelState model, string dotnet = "dotnet",
        string npm = "npm", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(flags);
        ArgumentNullException.ThrowIfNull(model);
        var checks = new List<DevCheck>();
        var dir = options.ProjectDirectory;

        var sdk = await VersionAsync(dotnet, (string[])["--version"], dir, cancellationToken);
        checks.Add(sdk is { } v ? new(".NET SDK", DevCheckStatus.Ok, v)
            : new(".NET SDK", DevCheckStatus.Error, "dotnet was not found.", "Install the .NET 10 SDK (https://dot.net) and put dotnet on PATH."));

        checks.Add(Directory.Exists(dir) && Directory.GetFiles(dir, "*.csproj").Length > 0
            ? new("Host project", DevCheckStatus.Ok, Path.Combine(dir, options.ProjectName + ".csproj"))
            : new("Host project", DevCheckStatus.Error, $"No .csproj in {dir}.", "Run keel dev from the host project directory."));

        var ui = !flags.NoUi && options.WebAppDirectory is not null;
        if (ui)
        {
            var node = await VersionAsync("node", (string[])["--version"], dir, cancellationToken);
            checks.Add(node is null
                ? new("Node.js", DevCheckStatus.Error, "node was not found.", $"Install Node.js {MinimumNode} or later, or pass --no-ui.")
                : ParseVersion(node) is { } nv && nv < MinimumNode
                    ? new("Node.js", DevCheckStatus.Error, $"{node} is older than {MinimumNode}.", $"Install Node.js {MinimumNode} or later.")
                    : new("Node.js", DevCheckStatus.Ok, node));
            var npmVersion = await VersionAsync(npm, (string[])["--version"], dir, cancellationToken);
            checks.Add(npmVersion is null
                ? new("npm", DevCheckStatus.Error, "npm was not found.", "Install npm (it ships with Node.js), or pass --no-ui.")
                : new("npm", DevCheckStatus.Ok, npmVersion));
            checks.Add(WebApp(options.WebAppDirectory!));
        }
        else checks.Add(new("Web app", DevCheckStatus.Skipped, flags.NoUi ? "--no-ui" : $"'{DevOptions.Prefix}Web:AppDir' is not set."));

        if (options.DockerServices.Count == 0) checks.Add(new("Docker", DevCheckStatus.Skipped, "no compose services configured."));
        else if (flags.NoDocker) checks.Add(new("Docker", DevCheckStatus.Skipped, "--no-docker"));
        else
        {
            var docker = await VersionAsync("docker", (string[])["info", "--format", "{{.ServerVersion}}"], dir, cancellationToken);
            checks.Add(docker is null
                ? new("Docker", DevCheckStatus.Error, "The Docker daemon is not reachable.",
                    "Start Docker (Docker Desktop, OrbStack, colima, ...) or pass --no-docker when the services run elsewhere.")
                : new("Docker", DevCheckStatus.Ok, "server " + docker));
            var compose = await VersionAsync("docker", (string[])["compose", "version", "--short"], dir, cancellationToken);
            checks.Add(compose is null
                ? new("Docker Compose", DevCheckStatus.Error, "docker compose is not available.", "Install the Docker Compose v2 plugin.")
                : File.Exists(options.ComposeFile)
                    ? new("Docker Compose", DevCheckStatus.Ok, $"{compose}, {options.ComposeFile} ({string.Join(", ", options.DockerServices)})")
                    : new("Docker Compose", DevCheckStatus.Error, $"{options.ComposeFile} does not exist.", $"Fix '{DevOptions.Prefix}Docker:ComposeFile'."));
        }

        checks.Add(options.HasPostgres
            ? new("PostgreSQL", DevCheckStatus.Ok, options.HasPostgresAdmin
                ? "owner + admin connection strings set (database and roles are ensured)."
                : $"owner connection string set ('{KeelSettings.Keys.AdminConnectionString}' not set: database and roles must exist).")
            : new("PostgreSQL", DevCheckStatus.Warning, $"'{KeelSettings.Keys.OwnerConnectionString}' is not set.",
                "Set it (appsettings.Development.json) so keel dev can apply migrations."));
        checks.Add(!model.HasHistory
            ? new("Migrations", DevCheckStatus.Warning, $"No migration history in {options.DatabaseDirectory}.",
                "keel migrate diff initial --init (from the host project directory).")
            : model.Pending
                ? new("Migrations", DevCheckStatus.Warning, model.Describe(Path.GetRelativePath(options.ProjectDirectory, options.DatabaseDirectory)),
                    "Review the model change, then keel migrate diff <name> (or keel dev --auto-migrate <name>).")
                : new("Migrations", DevCheckStatus.Ok, "the model matches " + Path.Combine(options.DatabaseDirectory, "snapshot.json") + "."));
        checks.Add(options.HasClickHouse
            ? new("ClickHouse", DevCheckStatus.Ok, "endpoint set (keel ch apply).")
            : new("ClickHouse", DevCheckStatus.Skipped, $"'{KeelSettings.Keys.ClickHouseEndpoint}' is not set."));

        checks.Add(Port(ApiPort, options.ApiUrl));
        if (ui && options.WebUrl is { } webUrl) checks.Add(Port(UiPort, webUrl));

        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
        if (environment is { Length: > 0 } && !string.Equals(environment, "Development", StringComparison.OrdinalIgnoreCase))
            checks.Add(new("Environment", DevCheckStatus.Warning, $"ASPNETCORE_ENVIRONMENT is '{environment}'.",
                "Unset it or use Development: keel dev reads appsettings.Development.json."));
        return checks;
    }

    /// <summary>The checks as aligned lines (status, name, detail, fix).</summary>
    public static string Render(IReadOnlyList<DevCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var lines = checks.Select(c =>
        {
            var status = c.Status switch
            {
                DevCheckStatus.Ok => "ok  ",
                DevCheckStatus.Skipped => "skip",
                DevCheckStatus.Warning => "warn",
                _ => "FAIL",
            };
            return $"  [{status}] {c.Name,-15} {c.Detail}" + (c.Fix is null ? "" : $"\n         {"",-15} → {c.Fix}");
        });
        var errors = checks.Count(c => c.Status == DevCheckStatus.Error);
        var warnings = checks.Count(c => c.Status == DevCheckStatus.Warning);
        return string.Join('\n', lines) + "\n" + (errors > 0
            ? $"  {errors} problem(s) must be fixed first, {warnings} warning(s)."
            : $"  Ready ({warnings} warning(s)).");
    }

    private DevCheck Port(string name, string url)
    {
        var port = new Uri(url).Port;
        return _portInUse(port)
            ? new(name, DevCheckStatus.Warning, $"port {port} is already in use.", "Stop the process listening there (another host or dev server?).")
            : new(name, DevCheckStatus.Ok, $"port {port} is free.");
    }

    private static DevCheck WebApp(string app)
    {
        if (!File.Exists(Path.Combine(app, "package.json")))
            return new("Web app", DevCheckStatus.Error, $"No package.json in {app}.", $"Fix '{DevOptions.Prefix}Web:AppDir'.");
        for (var d = new DirectoryInfo(app); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "node_modules"))) return new("Web app", DevCheckStatus.Ok, app);
        return new("Web app", DevCheckStatus.Warning, $"No node_modules for {app}.", "Run npm install in the web workspace.");
    }

    private async Task<string?> VersionAsync(string file, IReadOnlyList<string> args, string dir, CancellationToken ct)
    {
        var result = await runner.RunAsync(new DevCommand(file, args, Directory.Exists(dir) ? dir : Environment.CurrentDirectory), null, ct);
        return result.Succeeded && result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var first, ..]
            ? first : null;
    }

    /// <summary>"v22.12.0" / "10.0.100" → version (null when unparsable).</summary>
    public static Version? ParseVersion(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = text.TrimStart('v', 'V').Split('.', '-', '+');
        return parts.Length >= 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
                                 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            ? new Version(major, minor) : null;
    }

    /// <summary>Whether something listens on the TCP port (read from the OS table; nothing is connected to).</summary>
    public static bool IsListening(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
