namespace Keel.Tooling.Dev;

/// <summary>
/// Thread-safe, line-prefixed output of the dev loop (<c>[api] ...</c>, <c>[web] ...</c>); the prefix is colored with ANSI codes when
/// <paramref name="color"/> (a terminal without <c>NO_COLOR</c>, see <see cref="ColorEnabled"/>).
/// </summary>
public sealed class DevConsole(TextWriter output, bool color = false)
{
    private readonly Lock _gate = new();

    public void Line(string tag, string text)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var prefix = $"[{tag}]".PadRight(9);
        lock (_gate)
        {
            if (color) output.WriteLine($"\u001b[{Color(tag)}m{prefix}\u001b[0m{text}");
            else output.WriteLine(prefix + text);
            output.Flush();
        }
    }

    /// <summary>True for an interactive terminal without <c>NO_COLOR</c>.</summary>
    public static bool ColorEnabled() =>
        !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("NO_COLOR") is not { Length: > 0 };

    private static string Color(string tag) => tag switch
    {
        "api" => "36",    // cyan
        "web" => "35",    // magenta
        "docker" => "34", // blue
        "seed" => "32",   // green
        _ => "33",        // yellow: keel
    };
}

/// <summary>A <see cref="TextWriter"/> whose lines go to <see cref="DevConsole.Line"/> under one tag (in-process keel commands).</summary>
public sealed class DevConsoleWriter(DevConsole console, string tag) : TextWriter
{
    private readonly System.Text.StringBuilder _line = new();

    public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

    public override void Write(char value)
    {
        lock (_line)
        {
            if (value == '\n')
            {
                console.Line(tag, _line.ToString().TrimEnd('\r'));
                _line.Clear();
            }
            else _line.Append(value);
        }
    }

    public override void Write(string? value)
    {
        if (value is null) return;
        foreach (var c in value) Write(c);
    }

    public override void WriteLine(string? value)
    {
        Write(value);
        Write('\n');
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _line.Length > 0) Write('\n');
        base.Dispose(disposing);
    }
}
