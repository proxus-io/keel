using System.Collections.Concurrent;
using Keel.Tooling;
using Keel.Tooling.Dev;

namespace Keel.Data.Tests.Tooling;

/// <summary>
/// <c>keel doctor</c> checks and the <c>keel dev</c> loop against a fake process runner: no real child process, container or database.
/// </summary>
public sealed class DevLoopTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "keel-devloop-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeRunner _runner = new();
    private readonly StringWriter _output = new();
    private readonly List<string> _keel = [];

    public DevLoopTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "host"));
        File.WriteAllText(Path.Combine(_root, "host", "Host.csproj"), "<Project />");
        Directory.CreateDirectory(Path.Combine(_root, "web", "app"));
        File.WriteAllText(Path.Combine(_root, "web", "app", "package.json"), "{}");
        Directory.CreateDirectory(Path.Combine(_root, "web", "node_modules")); // npm workspace: installed at the root
        Directory.CreateDirectory(Path.Combine(_root, "deploy"));
        File.WriteAllText(Path.Combine(_root, "deploy", "compose.yml"), "services: {}");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private DevOptions Options(Dictionary<string, string?>? values = null) =>
        DevOptions.FromSettings(new KeelSettings(values ?? DevPlanTests.Full), Path.Combine(_root, "host"));

    private static readonly DevModelState Clean = new(true, 0, 0);
    private static readonly DevSelf Self = new("dotnet", ["/app/Host.dll"], "/app/Host.dll");

    private DevLoop Loop(Func<int, bool>? ports = null, Func<string, Action, IDisposable>? watch = null, int failKeel = -1) =>
        new(_runner, new DevConsole(_output), new DevHooks
        {
            Keel = (args, _) =>
            {
                lock (_keel) _keel.Add(string.Join(' ', args));
                return Task.FromResult(_keel.Count == failKeel ? 1 : 0);
            },
            Self = Self,
            Npm = "npm",
            WatchRebuild = watch,
            StopGrace = TimeSpan.FromMilliseconds(100),
        }, new DevDoctor(_runner, ports ?? (_ => false)));

    [Fact]
    public async Task Doctor_ReportsMissingAndOldTools_WithFixes()
    {
        _runner.Respond = c => c.Display switch
        {
            "dotnet --version" => new(true, 0, "10.0.100\n"),
            "node --version" => new(true, 0, "v20.11.1\n"),
            "npm --version" => new(false, -1, "not found"),
            _ when c.Display.StartsWith("docker info", StringComparison.Ordinal) => new(true, 1, "Cannot connect to the Docker daemon"),
            _ => new(true, 0, "2.30.0"),
        };
        var checks = await new DevDoctor(_runner, port => port == 5090).CheckAsync(Options(), new DevFlags(), new DevModelState(true, 2, 0));
        DevCheck Check(string name) => checks.Single(c => c.Name == name);

        Assert.Equal(DevCheckStatus.Ok, Check(".NET SDK").Status);
        Assert.Equal(DevCheckStatus.Ok, Check("Host project").Status);
        Assert.Equal(DevCheckStatus.Error, Check("Node.js").Status);
        Assert.Contains("older than 22.12", Check("Node.js").Detail, StringComparison.Ordinal);
        Assert.Equal(DevCheckStatus.Error, Check("npm").Status);
        Assert.Equal(DevCheckStatus.Ok, Check("Web app").Status); // node_modules found in an ancestor
        Assert.Equal(DevCheckStatus.Error, Check("Docker").Status);
        Assert.Contains("--no-docker", Check("Docker").Fix, StringComparison.Ordinal);
        Assert.Equal(DevCheckStatus.Ok, Check("Docker Compose").Status);
        Assert.Equal(DevCheckStatus.Warning, Check("Migrations").Status);
        Assert.Contains("keel migrate diff <name>", Check("Migrations").Fix, StringComparison.Ordinal);
        Assert.Equal(DevCheckStatus.Warning, Check(DevDoctor.ApiPort).Status);
        Assert.Equal(DevCheckStatus.Ok, Check(DevDoctor.UiPort).Status);

        var text = DevDoctor.Render(checks);
        Assert.Contains("  [FAIL] Docker          The Docker daemon is not reachable.", text, StringComparison.Ordinal);
        Assert.EndsWith("3 problem(s) must be fixed first, 2 warning(s).", text, StringComparison.Ordinal);
        Assert.DoesNotContain(_runner.Runs, r => r.Arguments.Contains("up")); // read-only
    }

    [Fact]
    public async Task Doctor_SkipsNodeAndDocker_ForNoUiAndNoDocker()
    {
        _runner.Respond = _ => new(true, 0, "10.0.100\n");
        var checks = await new DevDoctor(_runner, _ => false).CheckAsync(Options(), new DevFlags(NoUi: true, NoDocker: true), Clean);
        Assert.Equal(DevCheckStatus.Skipped, checks.Single(c => c.Name == "Web app").Status);
        Assert.Equal(DevCheckStatus.Skipped, checks.Single(c => c.Name == "Docker").Status);
        Assert.DoesNotContain(checks, c => c.Name is "Node.js" or "npm" or DevDoctor.UiPort);
        Assert.Equal(["dotnet --version"], _runner.Runs.Select(r => r.Display));
        Assert.EndsWith("Ready (0 warning(s)).", DevDoctor.Render(checks), StringComparison.Ordinal);
        Assert.Equal(new Version(22, 12), DevDoctor.ParseVersion("v22.12.0"));
        Assert.Null(DevDoctor.ParseVersion("garbage"));
    }

    [Fact]
    public async Task Loop_StartsOnlyStoppedServices_RunsTheSteps_ThenSupervisesUntilCtrlC()
    {
        _runner.Respond = c => c.Display switch
        {
            var d when d.EndsWith("ps --status running -q postgres", StringComparison.Ordinal) => new(true, 0, "4f1c2a\n"),
            var d when d.EndsWith("ps --status running -q clickhouse", StringComparison.Ordinal) => new(true, 0, ""),
            _ => new(true, 0, "v24.1.0\n"),
        };
        var options = Options();
        var flags = new DevFlags(Seed: true);
        using var cts = new CancellationTokenSource();
        var run = Loop().RunAsync(DevPlan.Build(options, flags, Clean), options, flags, Clean, cts.Token);
        await _runner.WaitForStartsAsync(2);

        var compose = Path.Combine(_root, "deploy", "compose.yml");
        Assert.DoesNotContain(_runner.Runs, r => r.Arguments.SequenceEqual(["compose", "-f", compose, "up", "-d", "--wait", "postgres"]));
        Assert.Contains(_runner.Runs, r => r.Arguments.SequenceEqual(["compose", "-f", compose, "up", "-d", "--wait", "clickhouse"]));
        Assert.Equal(["db ensure", "bootstrap-roles", "migrate apply", "ch apply", "emit ts " + options.GeneratedDirectory], _keel);
        var seed = Assert.Single(_runner.Runs, r => r.Arguments.Contains("seed"));
        Assert.Equal(["/app/Host.dll", "keel", "demo", "seed"], seed.Arguments);
        Assert.Equal(options.ProjectDirectory, seed.WorkingDirectory);

        var (api, web) = (_runner.Started[0], _runner.Started[1]);
        Assert.Equal(["watch", "--no-hot-reload"], api.Command.Arguments);
        Assert.Equal("1", api.Command.Environment!["DOTNET_WATCH_SUPPRESS_EMOJIS"]);
        Assert.Equal(["run", "dev"], web.Command.Arguments);
        Assert.Equal(options.WebAppDirectory, web.Command.WorkingDirectory);
        api.Emit("Now listening on: http://localhost:5090");
        web.Emit("VITE ready");

        await cts.CancelAsync(); // Ctrl+C: the children get the grace period, then they are killed
        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(api.Killed && web.Killed);
        var text = _output.ToString();
        Assert.Contains("[docker] 'postgres' is running (left as it is).", text, StringComparison.Ordinal);
        Assert.Contains("[api]    Now listening on: http://localhost:5090", text, StringComparison.Ordinal);
        Assert.Contains("[web]    VITE ready", text, StringComparison.Ordinal);
        Assert.Contains("[keel]     UI        http://localhost:5174", text, StringComparison.Ordinal);
        Assert.Contains("[keel]   Stopping...", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Loop_AChildExiting_StopsTheOthers_WithItsExitCode()
    {
        _runner.Respond = _ => new(true, 0, "v24.1.0\n");
        var options = Options();
        var flags = new DevFlags(NoDocker: true);
        var run = Loop().RunAsync(DevPlan.Build(options, flags, Clean), options, flags, Clean, CancellationToken.None);
        await _runner.WaitForStartsAsync(2);
        _runner.Started[0].Exit(3); // the host crashed
        Assert.Equal(3, await run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(_runner.Started[1].Killed);
        Assert.Contains("api exited with code 3; stopping the others.", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Loop_StopsAtTheFirstFailedStep_AndOnDoctorErrors_AndOnBusyPorts()
    {
        _runner.Respond = _ => new(true, 0, "v24.1.0\n");
        var options = Options();
        var flags = new DevFlags(NoDocker: true);
        var steps = DevPlan.Build(options, flags, Clean);
        Assert.Equal(1, await Loop(failKeel: 3).RunAsync(steps, options, flags, Clean, CancellationToken.None)); // migrate apply fails
        Assert.Equal(["db ensure", "bootstrap-roles", "migrate apply"], _keel);
        Assert.Empty(_runner.Started);
        Assert.Contains("Step failed: keel migrate apply.", _output.ToString(), StringComparison.Ordinal);

        _keel.Clear();
        Assert.Equal(1, await Loop(ports: p => p == 5174).RunAsync(steps, options, flags, Clean, CancellationToken.None));
        Assert.Contains("[FAIL] UI port         port 5174 is already in use.", _output.ToString(), StringComparison.Ordinal);

        _runner.Respond = c => c.FileName == "dotnet" ? new(false, -1, "") : new(true, 0, "v24.1.0\n");
        Assert.Equal(1, await Loop().RunAsync(steps, options, flags, Clean, CancellationToken.None));
        Assert.Empty(_keel); // nothing ran
        Assert.Empty(_runner.Started);
    }

    [Fact]
    public async Task Loop_ReEmitsTheClients_AfterEveryRebuild()
    {
        _runner.Respond = _ => new(true, 0, "v24.1.0\n");
        Action? rebuilt = null;
        string? watched = null;
        var options = Options();
        var flags = new DevFlags(NoDocker: true, NoUi: true);
        using var cts = new CancellationTokenSource();
        var run = Loop(watch: (dll, action) =>
        {
            watched = dll;
            rebuilt = action;
            return new CancellationTokenSource();
        }).RunAsync(DevPlan.Build(options, flags, Clean), options, flags, Clean, cts.Token);
        await _runner.WaitForStartsAsync(1);
        Assert.Equal("/app/Host.dll", watched);

        rebuilt!();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!_runner.Runs.Any(r => r.Arguments.Contains("status")) && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.Contains(_runner.Runs, r => r.Arguments.SequenceEqual(["/app/Host.dll", "keel", "emit", "ts", options.GeneratedDirectory!]));
        Assert.Contains(_runner.Runs, r => r.Arguments.SequenceEqual(["/app/Host.dll", "keel", "migrate", "status"]));
        await cts.CancelAsync();
        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void Console_PrefixesAndColorsLines_AndTheWriterSplitsLines()
    {
        var plain = new StringWriter();
        var console = new DevConsole(plain);
        using (var writer = new DevConsoleWriter(console, "keel"))
        {
            writer.WriteLine("Applied 001_init");
            writer.Write("partial ");
            writer.Write("line\r\nnext");
        }
        Assert.Equal("[keel]   Applied 001_init\n[keel]   partial line\n[keel]   next\n", plain.ToString().ReplaceLineEndings("\n"));
        var colored = new StringWriter();
        new DevConsole(colored, color: true).Line("api", "x");
        Assert.StartsWith("\u001b[36m[api]", colored.ToString(), StringComparison.Ordinal);
        Assert.Equal("dotnet watch '--a b'", new DevCommand("/usr/local/share/dotnet/dotnet", ["watch", "--a b"], "/").Display);
    }

    private sealed class FakeRunner : IDevProcessRunner
    {
        public Func<DevCommand, DevProcessResult> Respond { get; set; } = _ => new(true, 0, "");
        public ConcurrentQueue<DevCommand> RunQueue { get; } = new();
        public IReadOnlyList<DevCommand> Runs => [.. RunQueue];
        public List<FakeProcess> Started { get; } = [];
        private readonly SemaphoreSlim _starts = new(0);

        public Task<DevProcessResult> RunAsync(DevCommand command, Action<string>? onLine, CancellationToken cancellationToken)
        {
            RunQueue.Enqueue(command);
            var result = Respond(command);
            foreach (var line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) onLine?.Invoke(line);
            return Task.FromResult(result);
        }

        public IDevProcess Start(DevCommand command, Action<string> onLine)
        {
            var process = new FakeProcess(command, onLine);
            lock (Started) Started.Add(process);
            _starts.Release();
            return process;
        }

        public async Task WaitForStartsAsync(int count)
        {
            for (var i = 0; i < count; i++) Assert.True(await _starts.WaitAsync(TimeSpan.FromSeconds(10)), "the process was not started");
        }
    }

    private sealed class FakeProcess(DevCommand command, Action<string> onLine) : IDevProcess
    {
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public DevCommand Command { get; } = command;
        public bool Killed { get; private set; }
        public Task<int> Exited => _exit.Task;
        public void Emit(string line) => onLine(line);
        public void Exit(int code) => _exit.TrySetResult(code);

        public void Kill()
        {
            Killed = true;
            _exit.TrySetResult(137);
        }
    }
}
