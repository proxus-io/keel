using Keel.AspNetCore;
using Keel.AspNetCore.Auth;
using Keel.Generated;
using Keel.Metadata;
using Keel.Tooling;
using Sample.Host.Seeding;

namespace Sample.Host;

/// <summary>
/// The host's command line: <c>keel dev-token ...</c> (Keel.AspNetCore), <c>keel seed</c> (demo data, this sample) and every
/// <see cref="KeelCommands"/> command (emit, migrate, ch apply, bootstrap-roles). Returns true when <c>args</c> was a keel command.
/// </summary>
internal static class HostCommands
{
    private const string ExtraUsage = """
          keel dev-token --user <guid> --tenant <guid> --roles A,B [--name <name>] [--minutes <n>]
          keel seed
          keel files gc --tenant <id> | --all-tenants
        """;

    public static async Task<bool> TryRunAsync(string[] args, IConfiguration configuration)
    {
        if (args is not ["keel", ..]) return false;
        var options = KeelOptions.FromConfiguration(configuration);
        var registry = new ModelRegistry(KeelModules.All);
        var code = KeelDevTokens.Run(args, options.Auth);
        if (code < 0 && args is ["keel", "seed"]) code = await DemoSeed.RunAsync(registry, configuration, Console.Out);
        if (code < 0) code = await Keel.AspNetCore.Files.KeelFileCommands.RunAsync(args, options, key => configuration[key], Console.Out);
        if (code < 0)
        {
            code = await KeelCommands.RunAsync(args, registry, new KeelSettings(key => configuration[key]));
            if (args is ["keel"] or ["keel", "help"]) Console.WriteLine(ExtraUsage);
        }
        if (code > 0) Environment.ExitCode = code;
        return true;
    }
}
