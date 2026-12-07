using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Keel.Tooling.Dev;

/// <summary>A child process to run: file, arguments (passed as an argument list, never through a shell), directory, extra environment.</summary>
public sealed record DevCommand(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory,
    IReadOnlyDictionary<string, string>? Environment = null)
{
    /// <summary>The command as a shell line (for plans and hints; arguments with spaces or quotes are quoted).</summary>
    public string Display => string.Join(' ', new[] { ShortName(FileName) }.Concat(Arguments).Select(Quote));

    /// <summary><c>dotnet</c> for the muxer wherever it is installed; other programs as given.</summary>
    public static string ShortName(string fileName) =>
        Path.GetFileNameWithoutExtension(fileName) == "dotnet" ? "dotnet" : fileName;

    public static string Quote(string arg) =>
        arg.Length > 0 && arg.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':' or '=' or ',' or '@' or '+')
            ? arg : "'" + arg.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}

/// <summary>The result of a one-shot command: <see cref="Started"/> is false when the program was not found.</summary>
public sealed record DevProcessResult(bool Started, int ExitCode, string Output)
{
    public bool Succeeded => Started && ExitCode == 0;
}

/// <summary>A running long-lived child (the host under <c>dotnet watch</c>, the Vite dev server).</summary>
public interface IDevProcess
{
    /// <summary>Completes with the exit code when the process exited.</summary>
    Task<int> Exited { get; }

    /// <summary>Kills the process and its children (no-op when it already exited).</summary>
    void Kill();
}

/// <summary>Starts child processes (<see cref="SystemDevProcessRunner"/>; tests use a fake, so no real process is spawned).</summary>
public interface IDevProcessRunner
{
    /// <summary>Runs a command to completion, capturing stdout and stderr (each line also goes to <paramref name="onLine"/>).</summary>
    Task<DevProcessResult> RunAsync(DevCommand command, Action<string>? onLine, CancellationToken cancellationToken);

    /// <summary>Starts a long-running command whose stdout/stderr lines go to <paramref name="onLine"/>; throws
    /// <see cref="DevConfigException"/> when the program cannot be started.</summary>
    IDevProcess Start(DevCommand command, Action<string> onLine);
}

/// <summary><see cref="IDevProcessRunner"/> on <see cref="Process"/> (no shell, AOT-safe).</summary>
public sealed class SystemDevProcessRunner : IDevProcessRunner
{
    public static readonly SystemDevProcessRunner Instance = new();

    public async Task<DevProcessResult> RunAsync(DevCommand command, Action<string>? onLine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var output = new StringBuilder();
        var gate = new Lock();
        void Line(string line)
        {
            lock (gate) output.AppendLine(line);
            onLine?.Invoke(line);
        }
        using var process = Create(command, Line);
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            return new DevProcessResult(false, -1, ex.Message);
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        lock (gate) return new DevProcessResult(true, process.ExitCode, output.ToString());
    }

    public IDevProcess Start(DevCommand command, Action<string> onLine)
    {
        ArgumentNullException.ThrowIfNull(command);
        var process = Create(command, onLine);
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            process.Dispose();
            throw new DevConfigException($"Cannot start '{command.FileName}': {ex.Message}");
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return new Running(process);
    }

    private static Process Create(DevCommand command, Action<string> onLine)
    {
        var start = new ProcessStartInfo(command.FileName)
        {
            WorkingDirectory = command.WorkingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in command.Arguments) start.ArgumentList.Add(arg);
        if (command.Environment is not null)
            foreach (var (key, value) in command.Environment) start.Environment[key] = value;
        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
        return process;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Exited meanwhile.
        }
        catch (Win32Exception)
        {
            // Not ours to kill any more.
        }
    }

    private sealed class Running : IDevProcess
    {
        private readonly Process _process;

        public Running(Process process)
        {
            _process = process;
            Exited = WaitAsync();
        }

        public Task<int> Exited { get; }

        private async Task<int> WaitAsync()
        {
            await _process.WaitForExitAsync();
            var code = _process.ExitCode;
            _process.Dispose();
            return code;
        }

        public void Kill()
        {
            if (!Exited.IsCompleted) TryKill(_process);
        }
    }
}
