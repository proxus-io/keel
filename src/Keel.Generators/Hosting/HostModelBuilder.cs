using Keel.Generators.Common;
using Microsoft.CodeAnalysis;

namespace Keel.Generators.Hosting;

/// <summary>
/// Discovers module manifests from referenced assembly <b>symbols</b> (their [KeelModuleManifest] and [KeelModule]
/// attributes) and orders them by DependsOn. No reflection, no assembly loading.
/// </summary>
internal static class HostModelBuilder
{
    public static HostModel? Build(Compilation compilation, CancellationToken ct)
    {
        var hostAttribute = compilation.Assembly.FindAttribute(KnownNames.KeelHostAttribute);
        if (hostAttribute is null) return null;
        var location = LocationInfo.From(hostAttribute);

        var modules = new List<ModuleRef>();
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            ct.ThrowIfCancellationRequested();
            var manifest = assembly.FindAttribute(KnownNames.KeelModuleManifestAttribute);
            if (manifest is not { ConstructorArguments.Length: 1 } || manifest.ConstructorArguments[0].Value is not INamedTypeSymbol type)
                continue;
            var moduleAttribute = assembly.FindModuleAttribute();
            var name = moduleAttribute?.GetConstructorString(0) ?? TrimSuffix(type.Name, "ModuleManifest");
            var dependsOn = moduleAttribute?.GetNamedStringArray("DependsOn") ?? [];
            modules.Add(new ModuleRef(name, type.GlobalName(), dependsOn.ToEquatableArray()));
        }

        // The host may itself be a module; its manifest is generated in this same compilation.
        if (compilation.Assembly.FindModuleAttribute() is { } own && own.GetConstructorString(0) is { Length: > 0 } ownName
            && Naming.IsValidCSharpIdentifier(ownName))
        {
            var type = $"global::{Naming.ToNamespace(compilation.AssemblyName)}.{ownName}ModuleManifest";
            modules.Add(new ModuleRef(ownName, type, own.GetNamedStringArray("DependsOn").ToEquatableArray()));
        }

        var diagnostics = new List<DiagnosticInfo>();
        var ordered = Sort(modules, location, diagnostics);
        return new HostModel(ordered.ToEquatableArray(), diagnostics.ToEquatableArray());
    }

    /// <summary>Kahn's algorithm; ties broken by module name (deterministic output).</summary>
    internal static List<ModuleRef> Sort(List<ModuleRef> modules, LocationInfo? location, List<DiagnosticInfo> diagnostics)
    {
        var byName = new Dictionary<string, ModuleRef>(StringComparer.Ordinal);
        foreach (var m in modules.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            if (byName.ContainsKey(m.Name))
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.DuplicateModule, location, m.Name));
            else
                byName.Add(m.Name, m);
        }

        foreach (var m in byName.Values)
            foreach (var dependency in m.DependsOn)
                if (!byName.ContainsKey(dependency))
                    diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.MissingDependency, location, m.Name, dependency));

        var result = new List<ModuleRef>(byName.Count);
        var done = new HashSet<string>(StringComparer.Ordinal);
        var remaining = byName.Values.OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
        while (remaining.Count > 0)
        {
            var next = remaining.FirstOrDefault(m => m.DependsOn.All(d => done.Contains(d) || !byName.ContainsKey(d)));
            if (next is null)
            {
                diagnostics.Add(DiagnosticInfo.Create(KeelDiagnostics.ModuleCycle, location,
                    string.Join(", ", remaining.Select(m => m.Name))));
                result.AddRange(remaining); // best effort so the host still compiles past the reported error
                break;
            }
            result.Add(next);
            done.Add(next.Name);
            remaining.Remove(next);
        }
        return result;
    }

    private static string TrimSuffix(string value, string suffix) =>
        value.EndsWith(suffix, StringComparison.Ordinal) ? value.Substring(0, value.Length - suffix.Length) : value;
}
