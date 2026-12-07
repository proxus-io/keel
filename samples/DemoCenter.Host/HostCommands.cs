using DemoCenter.Host.Seeding;
using Keel.AspNetCore;
using Keel.AspNetCore.Auth;
using Keel.Generated;
using Keel.Metadata;
using Keel.Tooling;

namespace DemoCenter.Host;

/// <summary>The host's command line: <c>keel demo seed</c>, <c>keel dev-token</c>, file commands and every <see cref="KeelCommands"/> command.</summary>
internal static class HostCommands
{
    private const string ExtraUsage = """
          keel demo seed
          keel dev-token --user <guid> --tenant <guid> --roles A,B [--name <name>] [--minutes <n>]
          keel files gc --tenant <id> | --all-tenants
          keel telemetry derive [--entity <id>] (--tenant <id> | --all-tenants) [--rederive] [--from <iso>] [--to <iso>]
        """;

    public static async Task<bool> TryRunAsync(string[] args, IConfiguration configuration)
    {
        if (args is not ["keel", ..]) return false;
        var options = KeelOptions.FromConfiguration(configuration);
        var registry = new ModelRegistry(KeelModules.All);
        var code = KeelDevTokens.Run(args, options.Auth);
        if (code < 0 && args is ["keel", "demo", "seed"]) code = await DemoSeedRunner.RunAsync(options, Console.Out);
        if (code < 0) code = await Keel.AspNetCore.Files.KeelFileCommands.RunAsync(args, options, key => configuration[key], Console.Out);
        if (code < 0 && args is ["keel", "telemetry", ..])
        {
            options.Modules = KeelModules.All;
            code = await Keel.AspNetCore.BusinessTime.KeelTelemetryCommands.RunAsync(args, options, key => configuration[key], Console.Out);
        }
        if (code < 0)
        {
            code = await KeelCommands.RunAsync(args, registry, new KeelSettings(key => configuration[key]));
            if (args is ["keel"] or ["keel", "help"]) Console.WriteLine(ExtraUsage);
        }
        if (code > 0) Environment.ExitCode = code;
        return true;
    }
}
