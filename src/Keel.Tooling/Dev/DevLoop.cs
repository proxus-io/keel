namespace Keel.Tooling.Dev;

/// <summary>How the dev loop invokes the host itself (<c>dotnet Host.dll</c> or the native executable) for host commands.</summary>
public sealed record DevSelf(string FileName, IReadOnlyList<string> Prefix, string? Assembly)
{
    public DevCommand Command(IReadOnlyList<string> args, string directory) =>
        new(FileName, [.. Prefix, .. args], directory, DevLoop.ChildEnvironment());

    /// <summary>The shell form for hints, e.g. <c>dotnet bin/Debug/net10.0/Host.dll</c> (paths relative to <paramref name="directory"/>).</summary>
    public string Display(string directory) =>
        string.Join(' ', new[] { DevCommand.ShortName(FileName) is var f && Path.IsPathRooted(f) ? Path.GetRelativePath(directory, f) : f }
            .Concat(Prefix.Select(p => Path.IsPathRooted(p) ? Path.GetRelativePath(directory, p) : p)).Select(DevCommand.Quote));

    /// <summary>The running host: <c>dotnet &lt;dll&gt;</c> when started through the muxer, else the executable.</summary>
    public static DevSelf Current()
    {
        var first = Environment.GetCommandLineArgs() is [var a0, ..] ? a0 : "";
        if (first.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            var dll = Path.GetFullPath(first);
            return new(DotnetHost(), [dll], dll);
        }
        var dllNextToIt = Path.Combine(AppContext.BaseDirectory, AppDomain.CurrentDomain.FriendlyName + ".dll");
        return new(Environment.ProcessPath ?? first, [], File.Exists(dllNextToIt) ? dllNextToIt : null);
    }

    /// <summary><c>DOTNET_HOST_PATH</c> (set by the SDK), the running muxer, or <c>dotnet</c> from PATH.</summary>
    public static string DotnetHost()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } h && File.Exists(h)) return h;
        return Environment.ProcessPath is { } p && Path.GetFileNameWithoutExtension(p) == "dotnet" ? p : "dotnet";
    }
}

/// <summary>What the dev loop needs from its host: in-process keel commands, the host's self invocation and the rebuild signal.</summary>
public sealed class DevHooks
{
    /// <summary>Runs a keel command in-process (arguments without the leading <c>keel</c>); returns the exit code.</summary>
    public required Func<IReadOnlyList<string>, CancellationToken, Task<int>> Keel { get; init; }

    public required DevSelf Self { get; init; }

    /// <summary>The dotnet muxer and npm (<c>npm.cmd</c> on Windows) used for checks and children.</summary>
    public string Dotnet { get; init; } = "dotnet";

    public string Npm { get; init; } = OperatingSystem.IsWindows() ? "npm.cmd" : "npm";

    /// <summary>Calls the action after every rebuild of the host assembly (debounced); null: no re-emit on rebuild.</summary>
    public Func<string, Action, IDisposable>? WatchRebuild { get; init; }

    /// <summary>How long children get to exit after Ctrl+C before they are killed.</summary>
    public TimeSpan StopGrace { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Executes a <see cref="DevPlan"/>: prerequisite checks (<see cref="DevDoctor"/>; errors and busy ports stop before anything changes), then the setup
/// steps in order (the first failure stops), then the long-running processes with prefixed, interleaved output until Ctrl+C (cancellation:
/// children get the grace period, then are killed with their process tree) or until one exits (the others are stopped). After every
/// rebuild of the host assembly the TypeScript clients are re-emitted and the model is re-checked against the snapshot.
/// </summary>
public sealed class DevLoop(IDevProcessRunner runner, DevConsole console, DevHooks hooks, DevDoctor? doctor = null)
{
    private readonly SemaphoreSlim _rebuild = new(1, 1);

    public async Task<int> RunAsync(IReadOnlyList<DevStep> steps, DevOptions options, DevFlags flags, DevModelState model, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(options);
        // A busy port would only fail later (the host or Vite cannot bind): for the dev loop it is a problem, not a warning.
        var checks = (await (doctor ?? new DevDoctor(runner)).CheckAsync(options, flags, model, hooks.Dotnet, hooks.Npm, ct))
            .Select(c => c is { Status: DevCheckStatus.Warning, Name: DevDoctor.ApiPort or DevDoctor.UiPort } ? c with { Status = DevCheckStatus.Error } : c)
            .ToList();
        foreach (var line in DevDoctor.Render([.. checks.Where(c => c.Status is DevCheckStatus.Warning or DevCheckStatus.Error)]).Split('\n'))
            console.Line("keel", line.TrimStart());
        if (checks.Any(c => c.Status == DevCheckStatus.Error)) return 1;

        foreach (var step in steps.Where(s => s.Kind != DevStepKind.Start))
        {
            ct.ThrowIfCancellationRequested();
            if (step.Kind == DevStepKind.Hint)
            {
                console.Line("keel", "! " + step.Text);
                continue;
            }
            console.Line("keel", "› " + step.Text);
            var ok = step.Kind switch
            {
                DevStepKind.Docker => await DockerAsync(options, step.Args[0], ct),
                DevStepKind.Keel => await hooks.Keel(step.Args, ct) == 0,
                _ => (await runner.RunAsync(hooks.Self.Command(step.Args, options.ProjectDirectory), l => console.Line("seed", l), ct)).Succeeded,
            };
            if (!ok)
            {
                console.Line("keel", $"Step failed: {step.Text}. Fix it and run keel dev again (keel doctor checks the prerequisites).");
                return 1;
            }
        }

        var starts = steps.Where(s => s.Kind == DevStepKind.Start).ToList();
        console.Line("keel", $"{options.ProjectName} is starting:");
        foreach (var line in DevPlan.Summary(options, flags, hooks.Self.Display(options.ProjectDirectory))) console.Line("keel", line);
        return await SuperviseAsync(starts, options, flags, ct);
    }

    private async Task<bool> DockerAsync(DevOptions options, string service, CancellationToken ct)
    {
        var compose = options.ComposeFile!;
        var ps = await runner.RunAsync(new DevCommand("docker", ["compose", "-f", compose, "ps", "--status", "running", "-q", service],
            options.ProjectDirectory), null, ct);
        if (!ps.Succeeded)
        {
            console.Line("docker", ps.Output.Trim());
            return false;
        }
        if (ps.Output.Trim().Length > 0)
        {
            console.Line("docker", $"'{service}' is running (left as it is).");
            return true;
        }
        var up = await runner.RunAsync(new DevCommand("docker", ["compose", "-f", compose, "up", "-d", "--wait", service], options.ProjectDirectory),
            l => console.Line("docker", l), ct);
        return up.Succeeded;
    }

    private async Task<int> SuperviseAsync(List<DevStep> starts, DevOptions options, DevFlags flags, CancellationToken ct)
    {
        var running = new List<(string Name, IDevProcess Process)>();
        try
        {
            foreach (var s in starts)
            {
                var name = s.Name ?? "run";
                running.Add((name, runner.Start(s.Command! with { Environment = Merge(s.Command!.Environment) }, l => console.Line(name, l))));
            }
        }
        catch (DevConfigException)
        {
            foreach (var (_, p) in running) p.Kill();
            throw;
        }

        using var watch = !flags.NoWatch && options.GeneratedDirectory is not null && hooks.WatchRebuild is { } w && hooks.Self.Assembly is { } dll
            ? w(dll, () => _ = RebuildAsync(options, ct))
            : null;
        var exited = Task.WhenAny(running.Select(r => r.Process.Exited));
        var stop = new TaskCompletionSource();
        await using (ct.Register(() => stop.TrySetResult()))
            await Task.WhenAny(exited, stop.Task);

        if (ct.IsCancellationRequested)
        {
            console.Line("keel", "Stopping...");
            await StopAsync(running, hooks.StopGrace);
            return 0;
        }
        var first = running.First(r => r.Process.Exited.IsCompleted);
        var code = await first.Process.Exited;
        console.Line("keel", $"{first.Name} exited with code {code}; stopping the others.");
        foreach (var (_, p) in running) p.Kill();
        await StopAsync(running, hooks.StopGrace);
        return code;
    }

    /// <summary>Re-emits the TypeScript clients from the rebuilt host and re-checks the model (child processes: the new assembly).</summary>
    public async Task RebuildAsync(DevOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.GeneratedDirectory is not { } generated) return;
        await _rebuild.WaitAsync(ct);
        try
        {
            console.Line("keel", "Host rebuilt: re-emitting the TypeScript clients.");
            foreach (var args in new[] { new[] { "keel", "emit", "ts", generated }, ["keel", "migrate", "status"] })
            {
                var result = await runner.RunAsync(hooks.Self.Command(args, options.ProjectDirectory), l => console.Line("keel", l), ct);
                if (!result.Succeeded) console.Line("keel", $"{string.Join(' ', args)} failed (exit {result.ExitCode}).");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutting down.
        }
        finally
        {
            _rebuild.Release();
        }
    }

    private static async Task StopAsync(List<(string Name, IDevProcess Process)> running, TimeSpan grace)
    {
        var all = Task.WhenAll(running.Select(r => r.Process.Exited));
        try
        {
            await all.WaitAsync(grace);
        }
        catch (TimeoutException)
        {
            foreach (var (_, p) in running) p.Kill();
            await all.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(static _ => { }, TaskScheduler.Default);
        }
    }

    /// <summary>The environment of host children: Development unless the developer chose an environment.</summary>
    public static IReadOnlyDictionary<string, string> ChildEnvironment() =>
        Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") is { Length: > 0 } || Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") is { Length: > 0 }
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { ["ASPNETCORE_ENVIRONMENT"] = "Development" };

    private static Dictionary<string, string> Merge(IReadOnlyDictionary<string, string>? extra)
    {
        var env = new Dictionary<string, string>(ChildEnvironment());
        if (extra is not null)
            foreach (var (k, v) in extra) env[k] = v;
        return env;
    }
}
