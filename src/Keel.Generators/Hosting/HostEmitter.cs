using Keel.Generators.Common;

namespace Keel.Generators.Hosting;

internal static class HostEmitter
{
    public static string Emit(HostModel model)
    {
        var w = new SourceBuilder().Header();
        w.Line("namespace Keel.Generated;").Line();
        w.Line("/// <summary>All Keel modules referenced by this host, ordered by their dependencies (compile-time composition).</summary>");
        w.Line("public static class KeelModules");
        w.Open();
        w.Line("public static global::System.Collections.Generic.IReadOnlyList<global::Keel.Modules.KeelModuleManifest> All { get; } =");
        w.Open("[");
        foreach (var module in model.Modules) w.Line($"new {module.ManifestType}(),");
        w.Close("];");
        w.Close();
        return w.ToString();
    }
}
